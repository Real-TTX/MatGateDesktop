using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// The agents of a Matgate (from 0.107 on; Matgate's docs/thixgate-plan.md, stage 6): a small service on a computer, whose screen, files and terminals Matgate passes on to
/// this app. Which of them a user may open Matgate decides (<c>GET /app/api/agent/&lt;id&gt;</c>); the agent's own password stays there. Opening an agent opens the first
/// of screen, files, terminal; the others open beside it, each as a session of its own: <see cref="MatgateScreen"/>, <see cref="AgentFileStore"/>, <see cref="AgentTerminal"/>.
/// </summary>
public static class MatgateAgents
{
    /// <summary>What the agent offers now, straight from Matgate.</summary>
    public static async Task<AgentStatus> StatusAsync(Guid accountId, Guid connectionId, CancellationToken cancellationToken = default)
    {
        var (account, token, id) = await MatgateService.SignedInForAsync(new RemoteConnection { MatgateAccountId = accountId, MatgateConnectionId = connectionId }, cancellationToken);
        try
        {
            using var http = MatgateService.CreateHttp(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(40)); // Matgate itself waits for an agent that does not answer
            using var response = await http.GetAsync(Address(account.ServerUrl, id), timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new BusinessException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden.", "This computer is no longer signed in at “{0}” – please sign in again.", account.Name),
                    HttpStatusCode.NotFound => F("Diesen Agenten gibt es in „{0}“ nicht (mehr), oder du darfst ihn nicht öffnen.", "This agent does not exist in “{0}” (any more), or you may not open it.", account.Name),
                    _ => F("Der MatGate-Server hat das nicht angenommen ({0}).", "The MatGate server did not accept that ({0}).", (int)response.StatusCode),
                });
            }

            var answer = await response.Content.ReadFromJsonAsync<StatusAnswer>(timeout.Token) ?? new StatusAnswer();
            return new AgentStatus
            {
                IsOnline = answer.Online,
                IsNotConnected = answer.Offline == "notConnected",
                Machine = answer.Machine ?? "",
                Platform = answer.Platform ?? "",
                Version = answer.Version ?? "",
                Services = [.. (answer.Services ?? []).Select(ServiceOf).OfType<AgentService>()],
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new BusinessException(F("Der MatGate-Server ist unter {0} nicht erreichbar.", "The MatGate server is not reachable at {0}.", account.ServerUrl));
        }
    }

    /// <summary>
    /// An agent as a session opens it: asks what it offers and takes the first of it - or the first of <paramref name="kind"/> (its files, a terminal). A message when it
    /// is not there or does not offer that.
    /// </summary>
    public static async Task<RemoteConnection> OpenAsync(RemoteConnection agent, ConnectionKind? kind = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var (account, _, id) = await MatgateService.SignedInForAsync(agent, cancellationToken);
        var status = await StatusAsync(account.Id, id, cancellationToken);
        if (!status.IsOnline)
        {
            throw new BusinessException(status.IsNotConnected
                ? F("„{0}“ ist nicht verbunden. Ist der Computer an?", "“{0}” is not connected. Is the computer on?", agent.Name)
                : F("Der MatGate-Server erreicht „{0}“ nicht.", "The MatGate server cannot reach “{0}”.", agent.Name));
        }

        var service = status.Services.FirstOrDefault(item => kind is null || item.Kind == kind) ?? throw new BusinessException(kind switch
        {
            ConnectionKind.Files => F("„{0}“ gibt keine Dateien frei.", "“{0}” shares no files.", agent.Name),
            ConnectionKind.Terminal => F("„{0}“ bietet kein Terminal an.", "“{0}” offers no terminal.", agent.Name),
            _ => F("„{0}“ bietet nichts an, was du öffnen darfst.", "“{0}” offers nothing you may open.", agent.Name),
        });
        return With(agent, status, service);
    }

    /// <summary>The same agent with another of its services: a session of its own beside the one that is open.</summary>
    public static RemoteConnection With(RemoteConnection agent, AgentStatus status, AgentService service)
    {
        var name = agent.Agent?.Name ?? agent.Name;
        return agent with
        {
            Id = SessionId(agent, service),
            Name = service.Kind == ConnectionKind.Screen ? name : $"{name} · {TitleOf(service)}",
            SessionOnMatgate = service.Kind == ConnectionKind.Screen,
            Agent = new AgentSession(service, status, name),
        };
    }

    /// <summary>What a service is called: "Bildschirm", "Dateien", a terminal as the agent calls it ("PowerShell").</summary>
    public static string TitleOf(AgentService service) => service.Kind switch
    {
        ConnectionKind.Screen => T("Bildschirm", "Screen"),
        ConnectionKind.Files => T("Dateien", "Files"),
        _ => service.Title.Length > 0 ? service.Title : T("Terminal", "Terminal"),
    };

    /// <summary>The second permission of a Mac (the first, to see the screen, comes as an error of the session).</summary>
    public static string InputBlockedText => T("Für Maus und Tastatur: „matgate-agent“ am Mac unter Datenschutz & Sicherheit › Bedienungshilfen einschalten, dann neu verbinden.",
        "For mouse and keyboard: switch on “matgate-agent” on the Mac under Privacy & Security › Accessibility, then connect again.");

    /// <summary>What the agent's screen says about itself, for a person; null: nothing worth a word.</summary>
    internal static string? StateText(string state) => state switch
    {
        "unavailable" => T("Der Bildschirm ist dort gerade nicht zu sehen.", "The screen cannot be shown there right now."),
        "nocad" => T("Strg+Alt+Entf nimmt der Agent dort nicht an.", "The agent does not take Ctrl+Alt+Del there."),
        "nosound" => T("Ton gibt es von dort nicht.", "There is no sound from there."),
        _ => null,
    };

    /// <summary>"/app/api/agent/&lt;id&gt;", or a part of it.</summary>
    internal static Uri Address(string serverUrl, Guid agent, string part = "", string query = "", bool webSocket = false)
    {
        var builder = new UriBuilder(serverUrl.TrimEnd('/') + "/app/api/agent/" + agent.ToString("D") + (part.Length > 0 ? "/" + part : "")) { Query = query };
        if (webSocket)
        {
            builder.Scheme = builder.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
        }

        return builder.Uri;
    }

    // The same id for the same service of the same agent: a session that is open is shown instead of a second one, and a terminal finds the program it left running. The account's
    // id is this computer's own, so two computers never take each other's terminal.
    private static Guid SessionId(RemoteConnection agent, AgentService service) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"agent/{agent.MatgateAccountId:N}/{agent.MatgateConnectionId:N}/{service.Kind}/{service.Id}")).AsSpan(0, 16));

    private static AgentService? ServiceOf(ServiceAnswer answer) => answer.Kind switch
    {
        "screen" => new AgentService(ConnectionKind.Screen, answer.Id ?? "", answer.Title ?? "", answer.WatchOnly),
        "files" => new AgentService(ConnectionKind.Files, answer.Id ?? "", answer.Title ?? ""),
        "terminal" => new AgentService(ConnectionKind.Terminal, answer.Id ?? "", answer.Title ?? ""),
        _ => null, // something newer
    };

    private sealed record StatusAnswer(bool Online = false, string? Offline = null, string? Machine = null, string? Platform = null, string? Version = null, IReadOnlyList<ServiceAnswer>? Services = null);

    private sealed record ServiceAnswer(string? Kind, string? Id, string? Title, bool WatchOnly = false);
}
