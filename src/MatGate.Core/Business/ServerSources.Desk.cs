using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Mat.Remote.Contracts.Desk;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// The desk side of a server in the menu (Desk-API v1, with the token of its desk part): the waiting queue (<c>GET /app/api/desk/sessions</c>, the hosts of the
/// kind "quick" - QuickDesk, "Diesen PC freigeben"), the own computers (<c>GET /app/api/desk/devices</c> and, feature "computers", <c>GET /app/api/desk/computers</c>),
/// the invitations (<c>POST /app/api/desk/invites</c>; feature "invites": the list and taking one back), and a connection to a Desk-ID - typed in, from the queue or
/// from the computers - that is opened without being saved (or saved into the library). What was read last is kept in memory only (the counts of the menu).
/// </summary>
public static partial class ServerSources
{
    private static readonly ConcurrentDictionary<Guid, DeskQueue> Queues = new();
    private static readonly ConcurrentDictionary<Guid, IReadOnlyList<InviteResponse>> MadeHere = new();

    /// <summary>The waiting queue as last read, or null (never read, or not a signed-in desk server).</summary>
    public static DeskQueue? Queue(Guid id) => Find(id) is { HasDesk: true } source && Queues.TryGetValue(source.Id, out var queue) ? queue : null;

    /// <summary>Reads the waiting queue of a server (the hosts that wait for a supporter). Errors are kept with it and thrown.</summary>
    public static async Task<DeskQueue> RefreshQueueAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = RequireDesk(id);
        try
        {
            var entries = await GetAsync<List<DeskSessionEntry>>(source, DeskApi.SessionsPath, cancellationToken) ?? [];
            var queue = new DeskQueue([.. entries.Where(entry => entry.Kind != "device").OrderBy(entry => entry.Since)], AppClock.UtcNow);
            Queues[source.Id] = queue;
            RaiseChanged();
            return queue;
        }
        catch (BusinessException exception)
        {
            Queues[source.Id] = new DeskQueue(Queues.TryGetValue(source.Id, out var before) ? before.Entries : [], AppClock.UtcNow, exception.Message);
            RaiseChanged();
            throw;
        }
    }

    /// <summary>Reads the waiting queues of every signed-in desk server (the menu's counts, every half minute). Problems stay with each queue and in the log.</summary>
    public static async Task RefreshQueuesAsync(CancellationToken cancellationToken = default)
    {
        if (AccessPolicy.IsMatgateDisabled)
        {
            return;
        }

        foreach (var source in All().Where(source => source.HasDesk))
        {
            try
            {
                await RefreshQueueAsync(source.Id, cancellationToken);
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Server {source.Id}: queue - {exception.Message}");
            }
        }
    }

    /// <summary>
    /// The own computers of a server: the installed devices (unattended access, online or not) and the saved computers (feature "computers"), one row per Desk-ID,
    /// online ones first, then by name.
    /// </summary>
    public static async Task<IReadOnlyList<DeskComputer>> ComputersAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = RequireDesk(id);
        var devices = await GetAsync<List<DeviceEntry>>(source, DeskApi.DevicesPath, cancellationToken) ?? [];
        var saved = source.Has(DeskApi.FeatureComputers) ? await GetAsync<DeskComputerList>(source, DeskComputerPaths.Computers, cancellationToken) : null;
        var waiting = Queues.TryGetValue(source.Id, out var queue) ? queue.Entries.Select(entry => entry.DeskId).ToHashSet(StringComparer.Ordinal) : [];
        var rows = new Dictionary<string, DeskComputer>(StringComparer.Ordinal);
        foreach (var device in devices)
        {
            rows[device.DeskId] = new DeskComputer
            {
                DeskId = device.DeskId,
                Name = device.Name,
                Os = device.Os,
                Online = device.Online,
                IsDevice = true,
                Group = device.Assigned == DeviceAssignment.Group ? device.GroupName ?? "" : "",
                LastSeen = device.LastSeen,
            };
        }

        if (saved is not null)
        {
            var groups = saved.Groups.ToDictionary(group => group.Id, group => group.Name);
            foreach (var computer in saved.Computers)
            {
                var group = computer.GroupId is { } groupId && groups.TryGetValue(groupId, out var groupName) ? groupName : "";
                var mode = saved.Effective(computer).Mode;
                rows[computer.DeskId] = rows.TryGetValue(computer.DeskId, out var device)
                    ? device with { IsSaved = true, Name = computer.Name.Length > 0 ? computer.Name : device.Name, Note = computer.Note ?? "", Mode = mode, Group = group.Length > 0 ? group : device.Group }
                    : new DeskComputer { DeskId = computer.DeskId, Name = computer.Name, IsSaved = true, Group = group, Note = computer.Note ?? "", Mode = mode, Online = waiting.Contains(computer.DeskId) ? true : null };
            }
        }

        return [.. rows.Values.OrderByDescending(row => row.Online == true).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The invitations of the account that still count: from the server (feature "invites"), else the ones made here since the start.</summary>
    public static async Task<IReadOnlyList<InviteResponse>> InvitesAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = RequireDesk(id);
        if (!source.Has(DeskApi.FeatureInvites))
        {
            return [.. (MadeHere.TryGetValue(source.Id, out var made) ? made : []).Where(invite => invite.Expires > AppClock.UtcNow)];
        }

        return await GetAsync<List<InviteResponse>>(source, DeskApi.InvitesPath, cancellationToken) ?? [];
    }

    /// <summary>The server lists and takes back invitations (feature "invites"); else only the ones made here are shown, and none can be taken back.</summary>
    public static bool CanListInvites(ServerSource source) => source.Has(DeskApi.FeatureInvites);

    /// <summary>A new invitation for QuickDesk: the code a person types in (or the download that carries it), valid seven days. The note is for the supporter.</summary>
    public static async Task<InviteResponse> CreateInviteAsync(Guid id, string? note, CancellationToken cancellationToken = default)
    {
        var source = RequireDesk(id);
        var text = (note ?? "").Trim();
        if (text.Length > 200)
        {
            throw new BusinessException(T("Die Notiz ist zu lang (höchstens 200 Zeichen).", "The note is too long (at most 200 characters)."), "Note");
        }

        var (token, account) = Token(source);
        using var http = DeskServers.CreateHttp(token);
        using var response = await SendAsync(account, () => http.PostAsJsonAsync(account.ServerUrl + DeskApi.InvitesPath, new InviteRequest(text.Length > 0 ? text : null), DeskApi.Json, cancellationToken));
        var invite = await response.Content.ReadFromJsonAsync<InviteResponse>(DeskApi.Json, cancellationToken)
            ?? throw new BusinessException(T("Der Server hat keine Einladung geschickt.", "The server sent no invitation."));
        MadeHere.AddOrUpdate(source.Id, [invite], (_, list) => [invite, .. list]);
        RaiseChanged();
        return invite;
    }

    /// <summary>Takes an invitation back before its seven days are over (feature "invites"). A host that already came with it stays in the queue.</summary>
    public static async Task DeleteInviteAsync(Guid id, string code, CancellationToken cancellationToken = default)
    {
        var source = RequireDesk(id);
        if (!CanListInvites(source))
        {
            throw new BusinessException(T("Dieser Server kann Einladungen nicht zurücknehmen (erst MatDesk mit „invites“).", "This server cannot take invitations back (only a MatDesk with “invites”)."));
        }

        var (token, account) = Token(source);
        using var http = DeskServers.CreateHttp(token);
        using var _ = await SendAsync(account, () => http.DeleteAsync($"{account.ServerUrl}{DeskApi.InvitesPath}/{Uri.EscapeDataString(code)}", cancellationToken));
        MadeHere.AddOrUpdate(source.Id, [], (_, list) => [.. list.Where(invite => invite.Code != code)]);
        RaiseChanged();
    }

    /// <summary>The address a person opens to load QuickDesk with an invitation (one per system: "windows", "macos" …).</summary>
    public static string DownloadAddress(Guid id, string path) => Require(id).ServerUrl + (path.StartsWith('/') ? path : "/" + path);

    /// <summary>
    /// A connection to a Desk-ID on this server, opened as it is (not saved): typed in ("Neue Verbindung"), from the waiting queue or the own computers.
    /// <paramref name="viewOnly"/>: "Nur ansehen" - only where the server knows the modes.
    /// </summary>
    public static RemoteConnection ConnectionFor(Guid id, string deskIdText, string? name = null, bool viewOnly = false)
    {
        var source = RequireDesk(id);
        var deskId = DeskApi.ParseId(deskIdText)
            ?? throw new BusinessException(T("Die Desk-ID hat neun Ziffern (zum Beispiel 123 456 789).", "The Desk ID has nine digits (for example 123 456 789)."), "DeskId");
        if (viewOnly && !source.Desk!.CanViewOnly)
        {
            throw new BusinessException(F("„{0}“ kennt „Nur ansehen“ noch nicht – bitte den Server aktualisieren.", "“{0}” does not know “View only” yet – please update the server.", source.Name), "Mode");
        }

        return new RemoteConnection
        {
            Id = DeskConnectionId(source.Desk!.Id, deskId),
            Name = string.IsNullOrWhiteSpace(name) ? DeskApi.FormatId(deskId) : name.Trim(),
            Protocol = ConnectionProtocol.Desk,
            Host = deskId,
            DeskAccountId = source.Desk.Id,
            DeskServerUrl = source.Desk.ServerUrl,
            DeskViewOnly = viewOnly,
        };
    }

    /// <summary>A Desk-ID of this server as a connection of the own library (in <paramref name="folderId"/>), to open it again later.</summary>
    public static RemoteConnection SaveToLibrary(Guid id, string deskIdText, string? name, bool viewOnly, Guid? folderId = null)
    {
        var connection = ConnectionFor(id, deskIdText, name, viewOnly);
        return LibraryService.SaveConnection(connection with { Id = Guid.NewGuid(), FolderId = folderId });
    }

    /// <summary>The library already has a connection to this Desk-ID on this server.</summary>
    public static RemoteConnection? Saved(Guid id, string deskId) =>
        Find(id)?.Desk is { } desk
            ? LibraryService.Connections().FirstOrDefault(connection => connection.Protocol.IsDesk() && connection.Host == deskId && DeskServers.Resolve(connection.DeskAccountId, connection.DeskServerUrl)?.Id == desk.Id)
            : null;

    /// <summary>For the pictures and tests: what a server's queue showed last.</summary>
    internal static void SetQueueForTests(Guid id, DeskQueue queue)
    {
        Queues[Require(id).Id] = queue;
        RaiseChanged();
    }

    /// <summary>For the pictures and tests: invitations made here.</summary>
    internal static void SetInvitesForTests(Guid id, IReadOnlyList<InviteResponse> invites) => MadeHere[Require(id).Id] = invites;

    internal static void ForgetAllForTests()
    {
        Queues.Clear();
        MadeHere.Clear();
    }

    // The same id for the same Desk-ID on the same account: a session that is open already is shown instead of a second one.
    private static Guid DeskConnectionId(Guid accountId, string deskId)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"desk/{accountId:N}/{deskId}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static void ForgetDesk(Guid id)
    {
        Queues.TryRemove(id, out _);
        MadeHere.TryRemove(id, out _);
        RaiseChanged();
    }

    private static ServerSource RequireDesk(Guid id)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var source = Require(id);
        if (source.Desk is null)
        {
            throw new BusinessException(F("„{0}“ ist kein Desk-Server (Fernwartung erst ab MatGate-Server 0.66).", "“{0}” is not a desk server (remote support only from MatGate server 0.66 on).", source.Name));
        }

        if (!source.Desk.IsSignedIn)
        {
            throw new BusinessException(F("Dieser Computer ist bei „{0}“ für die Fernwartung nicht angemeldet (Server › Anmelden).", "This computer is not signed in for remote support at “{0}” (Servers › Sign in).", source.Name));
        }

        return source;
    }

    private static (string Token, DeskAccount Account) Token(ServerSource source)
    {
        var (account, token) = DeskServers.RequireSignedIn(source.Desk!.Id);
        return (token, account);
    }

    private static async Task<T?> GetAsync<T>(ServerSource source, string path, CancellationToken cancellationToken)
    {
        var (token, account) = Token(source);
        using var http = DeskServers.CreateHttp(token);
        using var response = await SendAsync(account, () => http.GetAsync(account.ServerUrl + path, cancellationToken));
        return await response.Content.ReadFromJsonAsync<T>(DeskApi.Json, cancellationToken);
    }

    /// <summary>One call to the Desk-API: 401 ends the sign-in here, every other refusal and an unreachable server become a message.</summary>
    private static async Task<HttpResponseMessage> SendAsync(DeskAccount account, Func<Task<HttpResponseMessage>> send)
    {
        HttpResponseMessage response;
        try
        {
            response = await send();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw new BusinessException(F("„{0}“ ist gerade nicht erreichbar.", "“{0}” is not reachable right now.", account.Name));
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        if (status == HttpStatusCode.Unauthorized)
        {
            DeskServers.MarkSignedOut(account.Id);
        }

        throw new BusinessException(status switch
        {
            HttpStatusCode.Unauthorized => F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden (Server › Anmelden).", "This computer is no longer signed in at “{0}” – please sign in again (Servers › Sign in).", account.Name),
            HttpStatusCode.Forbidden => F("„{0}“ erlaubt dir das nicht.", "“{0}” does not allow you to do this.", account.Name),
            HttpStatusCode.NotFound => F("„{0}“ kennt das nicht (mehr) – vielleicht ist der Server älter oder es ist schon weg.", "“{0}” does not know this (any more) – maybe the server is older or it is gone already.", account.Name),
            HttpStatusCode.TooManyRequests => T("Zu viele Anfragen – bitte gleich noch einmal.", "Too many requests – please try again in a moment."),
            _ => F("„{0}“ antwortet mit dem Fehler {1}.", "“{0}” answers with error {1}.", account.Name, (int)status),
        });
    }
}
