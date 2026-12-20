using Mat.Remote.Contracts.Desk;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// The servers of the menu as ONE list (<see cref="ServerSource"/>): a MatGate server and a desk server with the same address are one entry. Underneath
/// the two parts stay what they were - <see cref="MatgateService"/> (gateway, library) and <see cref="DeskServers"/> (Desk-API v1) with their own
/// sign-in and token - so the settings of earlier versions keep working without a migration step: the list is put together from them each time.
/// "Server hinzufügen" asks the address what it is (<see cref="CheckAsync"/>) and sets up every part it answers to; <see cref="CompleteAsync"/> adds the
/// part a server was missing from an earlier version (a MatGate server set up only as a gateway, or only as a desk server). The pages of a desk server -
/// waiting queue, own computers, invitations - are in ServerSources.Desk.cs. The policy <c>DisableMatgate</c> covers all of it.
/// </summary>
public static partial class ServerSources
{
    /// <summary>Something of a server changed that is not in the settings (the waiting queue was read, an invitation made).</summary>
    public static event EventHandler? Changed;

    /// <summary>Every server this computer knows, by name.</summary>
    public static IReadOnlyList<ServerSource> All()
    {
        var settings = SettingsService.Get();
        var sources = new List<ServerSource>();
        var desks = settings.DeskAccounts.ToList();
        foreach (var matgate in settings.MatgateAccounts)
        {
            var desk = desks.FirstOrDefault(account => SameAddress(account.ServerUrl, matgate.ServerUrl));
            if (desk is not null)
            {
                desks.Remove(desk);
            }

            sources.Add(new ServerSource { Matgate = matgate, Desk = desk });
        }

        sources.AddRange(desks.Select(desk => new ServerSource { Desk = desk }));
        return [.. sources.OrderBy(source => source.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The server with this id - the entry's own, or the id of one of its parts (a connection names the account it goes through).</summary>
    public static ServerSource? Find(Guid id) =>
        All().FirstOrDefault(source => source.Id == id || source.Matgate?.Id == id || source.Desk?.Id == id);

    /// <summary>The server of an address, or null.</summary>
    public static ServerSource? FindByAddress(string serverUrl) => All().FirstOrDefault(source => SameAddress(source.ServerUrl, serverUrl));

    public static ServerSource Require(Guid id) => Find(id) ?? throw new BusinessException(T("Diesen Server gibt es nicht mehr.", "This server no longer exists."));

    /// <summary>"MatGate-Server" or "MatDesk" (with the version when known).</summary>
    public static string DisplayKind(ServerSource source)
    {
        var kind = source.Kind == ServerSourceKind.Matgate ? T("MatGate-Server", "MatGate server") : DeskServers.DisplayKind(source.Desk?.Kind ?? "");
        return source.Version.Length > 0 ? $"{kind} {source.Version}" : kind;
    }

    /// <summary>
    /// Asks an address what it is: a desk server (<c>/app/api/desk/info</c>) and a MatGate server (<c>/health</c>) at the same time. A desk server that says
    /// it is a MatDesk is never taken for a MatGate server (its <c>/health</c> may answer too). Never throws for an unreachable or foreign address.
    /// </summary>
    public static async Task<ServerSourceCheck> CheckAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var url = NormalizeServerUrl(serverUrl);
        var deskTask = DeskServers.CheckAsync(url, cancellationToken);
        var matgateTask = MatgateService.CheckAsync(url, cancellationToken: cancellationToken);
        var desk = await deskTask;
        var matgate = await matgateTask;
        var isMatgate = desk.Info?.Kind switch
        {
            DeskApi.KindMatgate => true,
            DeskApi.KindMatDesk => false,
            _ => matgate.IsMatgate,
        };
        var version = isMatgate ? (matgate.Version.Length > 0 ? matgate.Version : desk.Info?.Version ?? "") : "";
        var message = (isMatgate, desk.Info) switch
        {
            (true, not null) => F("MatGate-Server {0} ist erreichbar: Verbindungen und Fernwartung (Desk).", "MatGate server {0} is reachable: connections and remote support (Desk).", version),
            (true, null) => F("MatGate-Server {0} ist erreichbar (ohne Desk – Fernwartung erst ab 0.66).", "MatGate server {0} is reachable (without Desk – remote support only from 0.66 on).", version),
            (false, not null) => desk.Message,
            _ => NoServer(url, desk.Message),
        };
        return new ServerSourceCheck(isMatgate, version, desk.Info, message);
    }

    /// <summary>
    /// "Server hinzufügen": the address is asked what it is, and every part it answers to is set up - a MatGate server as gateway AND desk server (one entry),
    /// a MatDesk as desk server. The name falls back to the one the server gives itself (else its host name).
    /// </summary>
    public static async Task<ServerSource> AddAsync(string name, string serverUrl, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureMatgateAllowed();
        var url = NormalizeServerUrl(serverUrl);
        if (FindByAddress(url) is not null)
        {
            throw new BusinessException(T("Dieser Server ist schon eingerichtet.", "This server is already set up."), nameof(ServerSource.ServerUrl));
        }

        CheckName(name);
        var check = await CheckAsync(url, cancellationToken);
        if (!check.IsServer)
        {
            throw new BusinessException(check.Message, nameof(ServerSource.ServerUrl));
        }

        var shown = NameFor(name, check, url);
        Guid id;
        if (check.IsMatgate)
        {
            var matgate = MatgateService.Save(new MatgateAccount { Name = shown, ServerUrl = url });
            SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == matgate.Id ? item with { LastChecked = AppClock.UtcNow, LastVersion = check.MatgateVersion } : item)]);
            id = matgate.Id;
        }
        else
        {
            id = Guid.NewGuid();
        }

        if (check.Desk is { } info)
        {
            DeskServers.Store(new DeskAccount { Id = check.IsMatgate ? Guid.NewGuid() : id, Name = shown, ServerUrl = url }, info);
        }

        Log.Info($"Server {id}: added ({(check.IsMatgate ? "matgate" : "")}{(check.IsDesk ? " desk" : "")}).");
        return Require(id);
    }

    /// <summary>
    /// Changes name and address of a server (both parts). Another address is asked again: it must still be what the server was (a MatGate server stays one),
    /// a part it now answers to is added; the sign-in of a part whose address changed ends (its token belongs to the old one).
    /// </summary>
    public static async Task<ServerSource> SaveAsync(Guid id, string name, string serverUrl, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureMatgateAllowed();
        var source = Require(id);
        var url = NormalizeServerUrl(serverUrl);
        if (All().Any(other => other.Id != source.Id && SameAddress(other.ServerUrl, url)))
        {
            throw new BusinessException(T("Dieser Server ist schon eingerichtet.", "This server is already set up."), nameof(ServerSource.ServerUrl));
        }

        CheckName(name);
        var shown = name.Trim().Length > 0 ? name.Trim() : source.Name;
        if (SameAddress(source.ServerUrl, url))
        {
            Rename(source, shown);
            return Require(source.Id);
        }

        var check = await CheckAsync(url, cancellationToken);
        if (!check.IsServer)
        {
            throw new BusinessException(check.Message, nameof(ServerSource.ServerUrl));
        }

        if (source.Matgate is not null && !check.IsMatgate)
        {
            throw new BusinessException(F("Unter {0} antwortet kein MatGate-Server. Einen anderen Server bitte neu hinzufügen.", "No MatGate server answers at {0}. Please add another server as a new one.", url), nameof(ServerSource.ServerUrl));
        }

        if (source.Matgate is { } matgate)
        {
            MatgateService.Save(matgate with { Name = shown, ServerUrl = url });
        }

        if (source.Desk is { } desk && check.Desk is null)
        {
            DeskServers.Delete(desk.Id);
        }
        else if (check.Desk is { } info)
        {
            var before = source.Desk;
            if (before is { IsSignedIn: true })
            {
                DeskServers.MarkSignedOut(before.Id);
            }

            DeskServers.Store((before ?? new DeskAccount { Id = source.Matgate is null ? source.Id : Guid.NewGuid() }) with
            {
                Name = shown,
                ServerUrl = url,
                DeviceId = null,
                ProtectedToken = "",
                DisplayName = "",
            }, info);
        }

        ForgetDesk(source.Id);
        return Require(source.Id);
    }

    /// <summary>Removes a server from this computer (both parts; signed in, it signs out there first). Connections that name it stay (they go direct, or say so when opened).</summary>
    public static async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var source = Require(id);
        if (source.Matgate is { } matgate)
        {
            if (matgate.IsSignedIn)
            {
                await MatgateService.SignOutAsync(matgate.Id, cancellationToken);
            }

            MatgateService.Delete(matgate.Id);
        }

        if (source.Desk is { } desk)
        {
            if (desk.IsSignedIn)
            {
                await DeskServers.SignOutAsync(desk.Id, cancellationToken);
            }

            DeskServers.Delete(desk.Id);
        }

        ForgetDesk(source.Id);
    }

    /// <summary>
    /// Signs this computer in at every part of the server that is not signed in yet: the MatGate server first (its library is read right after), then its
    /// desk side - two questions in the browser, because the Desk-API takes only the token of its own app. <paramref name="progress"/> says which one is next.
    /// </summary>
    public static async Task<ServerSource> SignInAsync(Guid id, Action<string> openBrowser, Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var source = Require(id);
        if (source.Matgate is { IsSignedIn: false } matgate)
        {
            progress?.Invoke(F("Bitte im Browser bei „{0}“ anmelden und diese App zulassen …", "Please sign in to “{0}” in the browser and allow this app …", source.Name));
            await MatgateService.SignInAsync(matgate.Id, openBrowser, cancellationToken);
            await MatgateService.RefreshLibraryAsync(matgate.Id, cancellationToken);
        }

        if (source.Desk is { IsSignedIn: false } desk)
        {
            progress?.Invoke(source.Matgate is null
                ? F("Bitte im Browser bei „{0}“ anmelden und den Zugriff für die Fernwartung zulassen (der Server nennt ihn „MatDesk“) …", "Please sign in to “{0}” in the browser and allow access for remote support (the server calls it “MatDesk”) …", source.Name)
                : F("Noch die Fernwartung: bitte im Browser bei „{0}“ auch den Zugriff für „MatDesk“ zulassen …", "Remote support as well: please also allow access for “MatDesk” at “{0}” in the browser …", source.Name));
            await DeskServers.SignInAsync(desk.Id, openBrowser, cancellationToken);
            await RefreshQueueAsync(source.Id, cancellationToken);
        }

        return Require(source.Id);
    }

    /// <summary>Signs this computer out at every part of the server (it tells the server; here the tokens and the library copy go).</summary>
    public static async Task SignOutAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = Require(id);
        if (source.Matgate is { IsSignedIn: true } matgate)
        {
            await MatgateService.SignOutAsync(matgate.Id, cancellationToken);
        }

        if (source.Desk is { IsSignedIn: true } desk)
        {
            await DeskServers.SignOutAsync(desk.Id, cancellationToken);
        }

        ForgetDesk(source.Id);
    }

    /// <summary>Asks a saved server again what it is and remembers the answer; a part it now answers to is added (<see cref="CompleteAsync"/>).</summary>
    public static async Task<ServerSourceCheck> RecheckAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var source = Require(id);
        var check = await CheckAsync(source.ServerUrl, cancellationToken);
        if (source.Matgate is { } matgate && check.IsMatgate)
        {
            SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == matgate.Id ? item with { LastChecked = AppClock.UtcNow, LastVersion = check.MatgateVersion } : item)]);
        }

        if (source.Desk is { } desk && check.Desk is { } info)
        {
            SettingsService.UpdateDeskAccounts(list => [.. list.Select(item => item.Id == desk.Id
                ? item with { Kind = info.Kind, Version = info.Version, Features = info.Features ?? [], LastChecked = AppClock.UtcNow }
                : item)]);
        }

        if (!AccessPolicy.IsConfigurationLocked)
        {
            AddMissingPart(Require(id), check);
        }

        return check;
    }

    /// <summary>
    /// The settings of an earlier version kept a MatGate server either as a gateway (MatGate-Server) or as a desk server (Desk), or both apart. A MatGate server
    /// is both: the part that is missing is added here (not signed in - the server's entry offers "Anmelden"). Asked at the start; a server that does not
    /// answer stays as it is. Problems go to the log only.
    /// </summary>
    public static async Task CompleteAsync(CancellationToken cancellationToken = default)
    {
        if (AccessPolicy.IsMatgateDisabled || AccessPolicy.IsConfigurationLocked)
        {
            return;
        }

        foreach (var source in All().Where(source => source.Kind == ServerSourceKind.Matgate && (source.Matgate is null || source.Desk is null)))
        {
            try
            {
                AddMissingPart(source, await CheckAsync(source.ServerUrl, cancellationToken));
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Server {source.Id}: {exception.Message}");
            }
        }
    }

    /// <summary>The address as both parts keep it: <c>https://host[/path]</c>, http only for this computer.</summary>
    public static string NormalizeServerUrl(string? text) => DeskServers.NormalizeServerUrl(text);

    private static void AddMissingPart(ServerSource source, ServerSourceCheck check)
    {
        if (source.Matgate is null && check.IsMatgate && source.Desk is { } desk)
        {
            var added = MatgateService.Save(new MatgateAccount { Name = desk.Name, ServerUrl = desk.ServerUrl });
            SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == added.Id ? item with { LastChecked = AppClock.UtcNow, LastVersion = check.MatgateVersion } : item)]);
            Log.Info($"Server {desk.Id}: the MatGate part was added ({added.Id}).");
        }

        if (source.Desk is null && check.Desk is { } info && source.Matgate is { } matgate)
        {
            var added = DeskServers.Store(new DeskAccount { Name = matgate.Name, ServerUrl = matgate.ServerUrl }, info);
            Log.Info($"Server {matgate.Id}: the desk part was added ({added.Id}).");
        }
    }

    private static void Rename(ServerSource source, string name)
    {
        if (source.Matgate is { } matgate && matgate.Name != name)
        {
            MatgateService.Save(matgate with { Name = name });
        }

        if (source.Desk is { } desk && desk.Name != name)
        {
            SettingsService.UpdateDeskAccounts(list => [.. list.Select(item => item.Id == desk.Id ? item with { Name = name } : item)]);
        }
    }

    private static void CheckName(string name)
    {
        if (name.Trim().Length > 80)
        {
            throw new BusinessException(T("Der Name ist zu lang (höchstens 80 Zeichen).", "The name is too long (at most 80 characters)."), nameof(ServerSource.Name));
        }
    }

    private static string NameFor(string name, ServerSourceCheck check, string url)
    {
        var trimmed = name.Trim();
        if (trimmed.Length > 0)
        {
            return trimmed;
        }

        if (check.Desk?.Name is { Length: > 0 } own)
        {
            return own.Length > 80 ? own[..80] : own;
        }

        return new Uri(url).Host;
    }

    // The desk side's own words when it says more than "no desk server" (not reachable, an old Desk-API).
    private static string NoServer(string url, string deskMessage) =>
        deskMessage.StartsWith(T("Unter ", "No desk"), StringComparison.Ordinal)
            ? F("Unter {0} antwortet weder ein MatGate-Server noch ein MatDesk.", "Neither a MatGate server nor a MatDesk answers at {0}.", url)
            : deskMessage;

    internal static bool SameAddress(string? first, string? second) =>
        string.Equals((first ?? "").Trim().TrimEnd('/'), (second ?? "").Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static void RaiseChanged() => Changed?.Invoke(null, EventArgs.Empty);
}
