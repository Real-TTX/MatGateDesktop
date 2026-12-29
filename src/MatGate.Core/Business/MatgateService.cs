using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>What a Matgate answered at <c>/health</c>.</summary>
public sealed record MatgateCheck(bool IsMatgate, string Version, string Message);

/// <summary>
/// Matgate as an optional addition (Matgate's docs/matgate-plan.md, stage 2). An account is a Matgate this computer knows: checked
/// (/health), signed in through the browser (Matgate's app API: /app/authorize with PKCE, back to 127.0.0.1, a device token for this
/// computer), its library read (/app/api/library, without passwords) and kept as a copy, single connections taken over into the own
/// library; connecting "über Matgate" goes through its relay (<see cref="MatgateRelay"/>).
/// </summary>
public static class MatgateService
{
    public const string ClientId = "thixgate"; // the id the servers know this app by (MatPhoto, MatPaper, MatDo, MatBill, MatGate/MatDesk register it): it stays

    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    public static IReadOnlyList<MatgateAccount> Accounts() => SettingsService.Get().MatgateAccounts;

    public static MatgateAccount? Find(Guid id) => Accounts().FirstOrDefault(account => account.Id == id);

    /// <summary>Adds or updates an account after the checks (address, name, policy). Another address ends the sign-in.</summary>
    public static MatgateAccount Save(MatgateAccount account)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureMatgateAllowed();
        var name = account.Name.Trim();
        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte geben Sie dem MatGate-Server einen Namen.", "Please give the MatGate server a name."), nameof(MatgateAccount.Name));
        }

        var url = CloudSyncService.NormalizeServerUrl(account.ServerUrl);
        var accounts = Accounts();
        if (accounts.Any(item => item.Id != account.Id && string.Equals(item.ServerUrl, url, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessException(T("Dieser MatGate-Server ist schon eingerichtet.", "This MatGate server is already set up."), nameof(MatgateAccount.ServerUrl));
        }

        var saved = account with { Name = name, ServerUrl = url, UserName = account.UserName.Trim() };
        if (Find(account.Id) is { } before && !string.Equals(before.ServerUrl, url, StringComparison.OrdinalIgnoreCase) && before.IsSignedIn)
        {
            // The token belongs to the old address.
            ForgetSignIn(before.Id);
            saved = saved with { DeviceId = null, ProtectedToken = "", DisplayName = "", LibraryFetched = null };
        }

        SettingsService.UpdateMatgateAccounts(list => [.. list.Where(item => item.Id != saved.Id), saved]);
        return saved;
    }

    /// <summary>Removes an account. Connections "über" it go direct again.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (Find(id) is null)
        {
            throw new BusinessException(T("Diesen MatGate-Server gibt es nicht mehr.", "This MatGate server no longer exists."));
        }

        foreach (var connection in LibraryService.Connections().Where(connection => connection.MatgateAccountId == id))
        {
            LibraryService.SaveConnection(connection with { Via = ConnectVia.Direct, MatgateAccountId = null, MatgateConnectionId = null });
        }

        ForgetSignIn(id);
        SettingsService.UpdateMatgateAccounts(list => [.. list.Where(item => item.Id != id)]);
    }

    /// <summary>Asks the server whether it is a Matgate (and which version); remembers the answer with a saved account.</summary>
    public static async Task<MatgateCheck> CheckAsync(string serverUrl, Guid? accountId = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var url = CloudSyncService.NormalizeServerUrl(serverUrl);
        MatgateCheck result;
        try
        {
            using var http = CreateHttp();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var health = await http.GetFromJsonAsync<HealthAnswer>(url + "/health", timeout.Token);
            result = health switch
            {
                { App: "matgate" } => new MatgateCheck(true, health.Version ?? "", F("MatGate-Server {0} ist erreichbar.", "MatGate server {0} is reachable.", health.Version)),
                { Status: "ok" } => new MatgateCheck(true, "", T("Der MatGate-Server ist erreichbar (eine ältere Version ohne Versionsangabe).", "The MatGate server is reachable (an older version without a version number).")),
                _ => new MatgateCheck(false, "", T("Unter dieser Adresse antwortet kein MatGate-Server.", "No MatGate server answers at this address.")),
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            result = new MatgateCheck(false, "", F("Der MatGate-Server ist unter {0} nicht erreichbar.", "The MatGate server is not reachable at {0}.", url));
        }

        if (accountId is { } id && Find(id) is not null && result.IsMatgate)
        {
            SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == id
                ? item with { LastChecked = AppClock.UtcNow, LastVersion = result.Version }
                : item)]);
        }

        return result;
    }

    /// <summary>The address that opens the account's Matgate in the browser.</summary>
    public static string BrowserAddress(Guid id) => Require(id).ServerUrl + "/";

    // ---- Sign-in ----

    /// <summary>
    /// Signs this computer in: opens Matgate's question "MatGate auf … zulassen?" in the browser (<paramref name="openBrowser"/>), where the
    /// user signs in as always (password, second factor, MatIdentity, Entra); Matgate sends a one-time code back to 127.0.0.1, which is
    /// traded - with the PKCE verifier only this process knows - for the device token. Waits at most five minutes.
    /// </summary>
    public static async Task<MatgateAccount> SignInAsync(Guid id, Action<string> openBrowser, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var account = Require(id);
        var token = await AppSignIn.RunAsync(account.ServerUrl, ClientId, AppInfo.DisplayName, F("„{0}“", "“{0}”", account.Name), () => CreateHttp(), openBrowser, cancellationToken);
        var protectedToken = TokenStore.Save(id.ToString("D"), token.Token, SecretKind.Matgate);
        SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == id
            ? item with
            {
                DeviceId = token.DeviceId,
                ProtectedToken = protectedToken,
                UserName = token.UserName,
                DisplayName = token.DisplayName,
            }
            : item)]);
        Log.Info($"Matgate {id}: signed in as device {token.DeviceId}.");
        return Require(id);
    }

    /// <summary>Signs this computer out: tells Matgate (its device goes there too) and forgets token and library here.</summary>
    public static async Task SignOutAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var account = Require(id);
        await TokenStore.UnlockAsync(id.ToString("D"), SecretKind.Matgate).WaitAsync(cancellationToken);
        if (ReadToken(account) is { } token)
        {
            try
            {
                using var http = CreateHttp(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var _ = await http.PostAsync(account.ServerUrl + "/app/api/logout", content: null, timeout.Token);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // Not reachable: the device stays listed in Matgate until it is removed there; here it is gone.
                Log.Warning($"Matgate {id}: sign-out not delivered ({exception.GetType().Name}).");
            }
        }

        ForgetSignIn(id);
        SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == id
            ? item with { DeviceId = null, ProtectedToken = "", DisplayName = "", LibraryFetched = null }
            : item)]);
    }

    // ---- Library ----

    /// <summary>The copy of the account's library on this computer; null before the first read.</summary>
    public static MatgateLibrary? Library(Guid id) => MatgateStore.Read(id);

    /// <summary>Reads the library from Matgate (only what changed travels: If-None-Match). An answer 401 means the device was signed out.</summary>
    public static async Task<MatgateLibrary> RefreshLibraryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var account = Require(id);
        var token = await RequireTokenAsync(account, cancellationToken);

        // Its version along with it: an older Matgate lists no files, websites and databases (the Matgate page says so).
        await CheckAsync(account.ServerUrl, id, cancellationToken);
        var cached = MatgateStore.Read(id);
        MatgateLibrary library;
        IReadOnlyList<string> features;
        try
        {
            using var http = CreateHttp(token);
            using var request = new HttpRequestMessage(HttpMethod.Get, account.ServerUrl + "/app/api/library?agents=1"); // an older Matgate does not know the question and lists none
            if (cached is { Revision.Length: > 0 })
            {
                request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"" + cached.Revision + "\""));
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await http.SendAsync(request, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                ForgetSignIn(id);
                SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == id
                    ? item with { DeviceId = null, ProtectedToken = "", LibraryFetched = null }
                    : item)]);
                throw new BusinessException(F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden.", "This computer is no longer signed in at “{0}” – please sign in again.", account.Name));
            }

            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
            {
                library = cached;
            }
            else if (response.IsSuccessStatusCode)
            {
                library = MatgateStore.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                MatgateStore.Write(id, library);
            }
            else
            {
                throw new BusinessException(F("Der MatGate-Server hat die Bibliothek nicht geliefert ({0}).", "The MatGate server did not deliver the library ({0}).", (int)response.StatusCode));
            }

            features = await FeaturesAsync(http, account, timeout.Token);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new BusinessException(F("Der MatGate-Server ist unter {0} nicht erreichbar.", "The MatGate server is not reachable at {0}.", account.ServerUrl));
        }

        SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item.Id == id
            ? item with { LibraryFetched = AppClock.UtcNow, DisplayName = library.User.DisplayName, UserName = library.User.UserName, Features = features }
            : item)]);
        return library;
    }

    // What the server can do for apps; one that does not say it (or not now) keeps what it said last.
    private static async Task<IReadOnlyList<string>> FeaturesAsync(HttpClient http, MatgateAccount account, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(account.ServerUrl + "/app/api/me", cancellationToken);
            return response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<MeAnswer>(cancellationToken) is { Features: { } features } ? features : account.Features;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            return account.Features;
        }
    }

    /// <summary>Reads the libraries of all signed-in accounts (start-up, every few minutes). Problems go to the log only.</summary>
    public static async Task RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        if (AccessPolicy.IsMatgateDisabled)
        {
            return;
        }

        foreach (var account in Accounts().Where(account => account.IsSignedIn))
        {
            try
            {
                await RefreshLibraryAsync(account.Id, cancellationToken);
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Matgate {account.Id}: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// A connection of Matgate as MatGate opens it: over Matgate's relay, with the login MatGate has (the user name from Matgate,
    /// the password asked at connect) - or, for a remote desktop whose login only Matgate has or that may only be watched, as a session
    /// on Matgate. Not saved; <see cref="TakeOver"/> saves one.
    /// </summary>
    public static RemoteConnection AsConnection(Guid accountId, MatgateConnectionItem item)
    {
        var protocol = item.ProtocolKind ?? throw new BusinessException(T("Diese Art von Verbindung öffnet diese App nicht.", "This app does not open this kind of connection."));
        if (item.IsWatchOnly && !protocol.IsScreen())
        {
            throw new BusinessException(T("Diese Verbindung darfst du auf dem MatGate-Server nur ansehen – das geht nur dort im Browser.", "You may only view this connection on the MatGate server – that only works there in the browser."));
        }

        return new RemoteConnection
        {
            Id = item.Id,
            Name = item.Name,
            Protocol = protocol,
            Host = item.Host,
            Port = item.Port == RemoteConnection.DefaultPort(protocol) ? 0 : item.Port,
            UserName = item.UserName,
            Domain = protocol.HasDomain() ? item.Domain : "",
            Notes = item.Notes,
            IgnoreCertificate = item.IgnoreCertificate,
            Url = item.Url,
            RootPath = item.RootPath,
            Database = item.Database,
            KeyboardLayout = KeyboardLayoutId(item.KeyboardLayout),
            Via = ConnectVia.Matgate,
            MatgateAccountId = accountId,
            MatgateConnectionId = item.Id,
            SessionOnMatgate = protocol.IsAgent() || (protocol.IsScreen() && (item.HasStoredLogin || item.IsWatchOnly)),
        };
    }

    /// <summary>The own connection taken over from this Matgate connection, if there is one.</summary>
    public static RemoteConnection? TakenOver(Guid accountId, Guid matgateConnectionId) =>
        LibraryService.Connections().FirstOrDefault(connection => connection.MatgateAccountId == accountId && connection.MatgateConnectionId == matgateConnectionId);

    /// <summary>
    /// Takes a Matgate connection over into the own library: same name, folder (created where missing), user and options, connecting
    /// over this Matgate. Taken over before: that one is returned.
    /// </summary>
    public static RemoteConnection TakeOver(Guid accountId, Guid matgateConnectionId)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureMatgateAllowed();
        Require(accountId);
        if (TakenOver(accountId, matgateConnectionId) is { } existing)
        {
            return existing;
        }

        var item = Library(accountId)?.Connections.FirstOrDefault(connection => connection.Id == matgateConnectionId)
            ?? throw new BusinessException(T("Diese Verbindung gibt es auf dem MatGate-Server nicht (mehr).", "This connection does not exist on the MatGate server (any more)."));
        if (item.ProtocolKind?.IsAgent() == true)
        {
            throw new BusinessException(LibraryService.AgentRefusal);
        }

        var connection = AsConnection(accountId, item) with { Id = Guid.NewGuid(), FolderId = EnsureFolder(item.Folder) };
        return LibraryService.SaveConnection(connection);
    }

    // ---- Writing back (Matgate's POST/PUT/DELETE /app/api/connections) ----

    /// <summary>The longest password Matgate takes.</summary>
    private const int MaxPasswordLength = 1024;

    private static readonly Version LoginVersion = new(0, 103);

    /// <summary>The account's Matgate takes a password and a private key for a connection from here (0.103 on, by the version of its last check; one that knows agents is newer, whatever it calls its version).</summary>
    public static bool TakesLogin(Guid accountId) =>
        Find(accountId) is { } account && (account.HasAgents || (Version.TryParse(account.LastVersion.Split('-')[0], out var version) && version >= LoginVersion));

    /// <summary>The user may create connections in the account's Matgate, and no policy keeps this computer from it.</summary>
    public static bool CanCreate(Guid accountId) =>
        !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled
        && Find(accountId) is { IsSignedIn: true } && Library(accountId)?.User.CanCreate == true;

    /// <summary>The user may change this connection in Matgate, and no policy keeps this computer from it.</summary>
    public static bool CanEdit(MatgateConnectionItem item) => item.CanEdit && !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled;

    /// <summary>The user may delete this connection in Matgate, and no policy keeps this computer from it.</summary>
    public static bool CanDelete(MatgateConnectionItem item) => item.CanDelete && !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled;

    /// <summary>The servers a new connection can be kept on.</summary>
    public static IReadOnlyList<MatgateAccount> AccountsForNew() => [.. Accounts().Where(account => CanCreate(account.Id))];

    /// <summary>A connection of the account's library copy, or null.</summary>
    public static MatgateConnectionItem? FindConnection(Guid accountId, Guid matgateConnectionId) =>
        Library(accountId)?.Connections.FirstOrDefault(item => item.Id == matgateConnectionId);

    /// <summary>The folders of the account's library with every folder above them ("Labor", "Labor/Linux"), sorted.</summary>
    public static IReadOnlyList<string> FolderPaths(Guid accountId)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var library = Library(accountId);
        foreach (var source in (library?.Folders ?? []).Select(folder => folder.Path).Concat((library?.Connections ?? []).Select(item => item.Folder)))
        {
            for (var path = CleanFolder(source); path.Length > 0 && paths.Add(path); path = path.Contains('/') ? path[..path.LastIndexOf('/')] : "")
            {
            }
        }

        return [.. paths.Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>One page of the account's connections for a list: search, protocol, folder (with its sub-folders), sort. Kinds this app does not open are left out.</summary>
    public static PagedList<MatgateConnectionItem> Query(Guid accountId, ConnectionQuery query, string folder)
    {
        var search = query.Search.Trim();
        var inside = CleanFolder(folder);
        var items = (Library(accountId)?.Connections ?? []).Where(item => item.ProtocolKind is not null
            && (query.Protocol is null || item.ProtocolKind == query.Protocol)
            && (search.Length == 0 || LibraryService.Matches(item, search))
            && (inside.Length == 0 || (CleanFolder(item.Folder) + "/").StartsWith(inside + "/", StringComparison.OrdinalIgnoreCase)));
        items = query.Sort switch
        {
            ConnectionSort.Host => items.OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase),
            ConnectionSort.Protocol => items.OrderBy(item => item.ProtocolKind).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => items.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var list = items.ToList();
        if (query.Descending)
        {
            list.Reverse();
        }

        var pageSize = Math.Clamp(query.PageSize, 1, 500);
        var page = Math.Clamp(query.Page, 1, Math.Max(1, (list.Count + pageSize - 1) / pageSize));
        return new PagedList<MatgateConnectionItem>([.. list.Skip((page - 1) * pageSize).Take(pageSize)], list.Count, page, pageSize);
    }

    /// <summary>
    /// Creates (<paramref name="matgateConnectionId"/> null) or changes a connection in the account's Matgate, then reads the library
    /// again. Matgate decides who may: creating needs "Verbindungen anlegen" (own) or "verwalten" (shared), changing "Bearbeiten".
    /// A change sends only what differs from <paramref name="seen"/> - the connection as the person saw it (default: the library copy) -, so a stale copy
    /// never overwrites what somebody else changed. A password or key goes to Matgate and nowhere else.
    /// </summary>
    public static async Task<MatgateConnectionItem> SaveConnectionAsync(Guid accountId, Guid? matgateConnectionId, MatgateConnectionDraft draft, MatgateConnectionItem? seen = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        AccessPolicy.EnsureConfigurationEditable();
        var account = Require(accountId);
        seen ??= matgateConnectionId is { } known ? FindConnection(accountId, known) : null;
        var checkedDraft = CheckLogin(CheckDraft(draft), account, seen);
        var token = await RequireTokenAsync(account, cancellationToken);
        var body = matgateConnectionId is null ? NewBody(checkedDraft) : ChangedBody(checkedDraft, seen);
        if (body.Count == 0 && seen is not null)
        {
            return seen;
        }

        MatgateConnectionItem saved;
        try
        {
            using var http = CreateHttp(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = matgateConnectionId is { } id
                ? await http.PutAsJsonAsync($"{account.ServerUrl}/app/api/connections/{id:D}", body, timeout.Token)
                : await http.PostAsJsonAsync($"{account.ServerUrl}/app/api/connections", body, timeout.Token);
            await ThrowForAsync(response, account, timeout.Token);
            saved = MatgateStore.ParseConnection(await response.Content.ReadAsStringAsync(timeout.Token));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new BusinessException(F("Der MatGate-Server ist unter {0} nicht erreichbar.", "The MatGate server is not reachable at {0}.", account.ServerUrl));
        }

        Log.Info($"Matgate {accountId}: connection {saved.Id} {(matgateConnectionId is null ? "created" : "changed")}.");
        if (seen is not null)
        {
            UpdateTakenOver(accountId, seen, saved);
        }

        await RefreshQuietlyAsync(accountId, cancellationToken);
        return saved;
    }

    // A connection taken over from it follows the change made here: "Verbinden" in the lists opens that one. Only fields that were still the server's - what
    // the person changed in the own library stays.
    private static void UpdateTakenOver(Guid accountId, MatgateConnectionItem seen, MatgateConnectionItem saved)
    {
        if (seen.ProtocolKind is null || saved.ProtocolKind is null)
        {
            return;
        }

        try
        {
            var (before, now) = (AsConnection(accountId, seen), AsConnection(accountId, saved));
            static T Follow<T>(T own, T before, T now) => Equals(own, before) ? now : own;
            foreach (var own in LibraryService.Connections().Where(connection => connection.MatgateAccountId == accountId && connection.MatgateConnectionId == saved.Id).ToList())
            {
                var followed = own with
                {
                    Name = Follow(own.Name, before.Name, now.Name),
                    Host = Follow(own.Host, before.Host, now.Host),
                    Port = Follow(own.Port, before.Port, now.Port),
                    UserName = Follow(own.UserName, before.UserName, now.UserName),
                    Domain = Follow(own.Domain, before.Domain, now.Domain),
                    Notes = Follow(own.Notes, before.Notes, now.Notes),
                    IgnoreCertificate = Follow(own.IgnoreCertificate, before.IgnoreCertificate, now.IgnoreCertificate),
                    KeyboardLayout = Follow(own.KeyboardLayout, before.KeyboardLayout, now.KeyboardLayout),
                    Url = Follow(own.Url, before.Url, now.Url),
                    RootPath = Follow(own.RootPath, before.RootPath, now.RootPath),
                    Database = Follow(own.Database, before.Database, now.Database),
                    // With credentials of its own it goes on signing in from here.
                    SessionOnMatgate = own.CredentialId is null ? Follow(own.SessionOnMatgate, before.SessionOnMatgate, now.SessionOnMatgate) : own.SessionOnMatgate,
                };
                if (followed != own)
                {
                    LibraryService.SaveConnection(followed);
                }
            }
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Matgate {accountId}: the connection taken over from {saved.Id} was not changed: {exception.Message}"); // it is saved on the server all the same
        }
    }

    /// <summary>Deletes a connection in the account's Matgate ("Verwalten" on it), then reads the library again.</summary>
    public static async Task DeleteConnectionAsync(Guid accountId, Guid matgateConnectionId, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        AccessPolicy.EnsureConfigurationEditable();
        var account = Require(accountId);
        var token = await RequireTokenAsync(account, cancellationToken);
        try
        {
            using var http = CreateHttp(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await http.DeleteAsync($"{account.ServerUrl}/app/api/connections/{matgateConnectionId:D}", timeout.Token);
            await ThrowForAsync(response, account, timeout.Token);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new BusinessException(F("Der MatGate-Server ist unter {0} nicht erreichbar.", "The MatGate server is not reachable at {0}.", account.ServerUrl));
        }

        Log.Info($"Matgate {accountId}: connection {matgateConnectionId} deleted.");
        await RefreshQuietlyAsync(accountId, cancellationToken);
    }

    /// <summary>A copy of a connection for the form of a new one: "… (Kopie)" in the same folder, without its password, key or credentials (they never leave Matgate).</summary>
    public static MatgateConnectionDraft CopyOf(MatgateConnectionItem item)
    {
        var name = item.Name + T(" (Kopie)", " (copy)");
        return MatgateConnectionDraft.Of(item) with
        {
            Name = name.Length > 200 ? name[..200] : name,
            UserName = item.UsesCredential ? "" : item.UserName,
            Domain = item.UsesCredential ? "" : item.Domain,
        };
    }

    // A new connection: everything the form has.
    private static Dictionary<string, object?> NewBody(MatgateConnectionDraft draft)
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = draft.Name,
            ["protocol"] = draft.Protocol.MatgateName(),
            ["host"] = draft.Host,
            ["port"] = draft.Port,
            ["userName"] = draft.UserName,
            ["domain"] = draft.Domain,
            ["folder"] = draft.Folder,
            ["notes"] = draft.Notes,
            ["keyboardLayout"] = draft.KeyboardLayout,
            ["ignoreCertificate"] = draft.IgnoreCertificate,
            ["shared"] = draft.Shared,
            ["url"] = draft.Protocol == ConnectionProtocol.Web ? draft.Url : null,
            ["rootPath"] = draft.Protocol.KindOf() == ConnectionKind.Files ? draft.RootPath : null,
            ["database"] = draft.Protocol.KindOf() == ConnectionKind.Database ? draft.Database : null,
        };
        AddLogin(body, draft);
        return body;
    }

    // A change: only what differs from the connection the person saw; without it (gone from the copy) what the form has.
    private static Dictionary<string, object?> ChangedBody(MatgateConnectionDraft draft, MatgateConnectionItem? seen)
    {
        if (seen is null)
        {
            var all = NewBody(draft);
            all.Remove("shared");
            return all;
        }

        var before = Cleaned(MatgateConnectionDraft.Of(seen));
        var body = new Dictionary<string, object?>();
        void Add(string field, object old, object now)
        {
            if (!Equals(old, now))
            {
                body[field] = now;
            }
        }

        static int PortOf(MatgateConnectionDraft item) => item.Port == 0 ? RemoteConnection.DefaultPort(item.Protocol) : item.Port;

        Add("name", before.Name, draft.Name);
        Add("protocol", before.Protocol.MatgateName(), draft.Protocol.MatgateName());
        if (draft.Protocol != ConnectionProtocol.Web) // a website: Matgate takes both from its address
        {
            Add("host", before.Host, draft.Host);
            if (PortOf(before) != PortOf(draft))
            {
                body["port"] = draft.Port;
            }
        }

        if (!seen.UsesCredential)
        {
            Add("userName", before.UserName, draft.UserName);
            Add("domain", before.Domain, draft.Domain);
        }

        Add("folder", before.Folder, draft.Folder);
        Add("notes", before.Notes, draft.Notes);
        Add("keyboardLayout", before.KeyboardLayout, draft.KeyboardLayout);
        Add("ignoreCertificate", before.IgnoreCertificate, draft.IgnoreCertificate);
        Add("url", before.Url, draft.Url);
        Add("rootPath", before.RootPath, draft.RootPath);
        Add("database", before.Database, draft.Database);
        AddLogin(body, draft);
        return body;
    }

    private static void AddLogin(Dictionary<string, object?> body, MatgateConnectionDraft draft)
    {
        if (draft.Password is not null)
        {
            body["password"] = draft.Password;
        }

        if (draft.PrivateKey is not null)
        {
            body["privateKey"] = draft.PrivateKey;
        }
    }

    // Password and key: only for a Matgate that takes them, never beside stored credentials; the key as SshKeys reads it (which is how Matgate reads it).
    private static MatgateConnectionDraft CheckLogin(MatgateConnectionDraft draft, MatgateAccount account, MatgateConnectionItem? seen)
    {
        var cleaned = draft.Protocol.HasKeyFile() ? draft : draft with { PrivateKey = null };
        if (cleaned.Password is null && cleaned.PrivateKey is null)
        {
            return cleaned;
        }

        var field = cleaned.Password is not null ? nameof(MatgateConnectionDraft.Password) : nameof(MatgateConnectionDraft.PrivateKey);
        if (seen?.UsesCredential == true)
        {
            throw new BusinessException(CredentialRefusal, field);
        }

        if (!TakesLogin(account.Id))
        {
            throw new BusinessException(F("„{0}“ nimmt Passwort und Schlüssel erst ab Version 0.103 von hier an.", "“{0}” takes a password and key from here only from version 0.103 on.", account.Name), field);
        }

        if (cleaned.Password is { Length: > MaxPasswordLength })
        {
            throw new BusinessException(F("Das Passwort ist zu lang (höchstens {0} Zeichen).", "The password is too long (at most {0} characters).", MaxPasswordLength), nameof(MatgateConnectionDraft.Password));
        }

        return cleaned.PrivateKey is { Length: > 0 } key ? cleaned with { PrivateKey = SshKeys.Check(key) } : cleaned;
    }

    private static string CredentialRefusal =>
        T("Diese Verbindung nutzt Zugangsdaten des Servers. Ändere sie dort.", "This connection uses credentials of the server. Change them there.");

    private static string CleanFolder(string folder) =>
        string.Join('/', folder.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // The fields as they go to Matgate: trimmed, and empty where the protocol has no such thing.
    private static MatgateConnectionDraft Cleaned(MatgateConnectionDraft draft) => draft with
    {
        Name = draft.Name.Trim(),
        Host = draft.Host.Trim(),
        UserName = draft.UserName.Trim(),
        Domain = draft.Protocol.HasDomain() ? draft.Domain.Trim() : "",
        Url = draft.Protocol == ConnectionProtocol.Web ? LibraryService.WebAddress(draft.Url) : "",
        RootPath = draft.Protocol.KindOf() == ConnectionKind.Files ? draft.RootPath.Trim() : "",
        Database = draft.Protocol.KindOf() == ConnectionKind.Database ? draft.Database.Trim() : "",
        Folder = CleanFolder(draft.Folder),
        Notes = draft.Notes.Trim(),
    };

    /// <summary>The checks of the form, before anything goes to Matgate (Matgate checks again).</summary>
    public static MatgateConnectionDraft CheckDraft(MatgateConnectionDraft draft)
    {
        var cleaned = Cleaned(draft);
        if (!Enum.IsDefined(cleaned.Protocol))
        {
            throw new BusinessException(T("Dieses Protokoll gibt es nicht.", "This protocol does not exist."), nameof(MatgateConnectionDraft.Protocol));
        }

        if (cleaned.Name.Length == 0)
        {
            throw new BusinessException(T("Bitte geben Sie der Verbindung einen Namen.", "Please give the connection a name."), nameof(MatgateConnectionDraft.Name));
        }

        if (cleaned.Name.Length > 200)
        {
            throw new BusinessException(T("Der Name ist zu lang (höchstens 200 Zeichen).", "The name is too long (at most 200 characters)."), nameof(MatgateConnectionDraft.Name));
        }

        if (cleaned.Protocol == ConnectionProtocol.Web)
        {
            if (!Uri.TryCreate(cleaned.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            {
                throw new BusinessException(T("Bitte geben Sie die Adresse der Website an (https://…).", "Please enter the address of the website (https://…)."), nameof(MatgateConnectionDraft.Url));
            }

            cleaned = cleaned with { Host = url.Host, Port = 0 };
        }

        if (cleaned.Host.Length == 0 && !cleaned.Protocol.IsAgent()) // an agent connects to Matgate itself
        {
            throw new BusinessException(T("Bitte geben Sie die Adresse an.", "Please enter the address."), nameof(MatgateConnectionDraft.Host));
        }

        if (cleaned.Host.Length > 253 || cleaned.Host.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
        {
            throw new BusinessException(T("Diese Adresse ist ungültig.", "This address is not valid."), nameof(MatgateConnectionDraft.Host));
        }

        if (cleaned.Port is < 0 or > 65535)
        {
            throw new BusinessException(T("Der Port liegt zwischen 1 und 65535 (leer: Standard).", "The port is between 1 and 65535 (empty: default)."), nameof(MatgateConnectionDraft.Port));
        }

        return cleaned;
    }

    // Matgate's answer as a message at the right field.
    private static async Task ThrowForAsync(HttpResponseMessage response, MatgateAccount account, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new BusinessException(F("Dieser Computer ist bei „{0}“ nicht mehr angemeldet – bitte neu anmelden.", "This computer is no longer signed in at “{0}” – please sign in again.", account.Name));
        }

        ProblemAnswer? problem = null;
        try
        {
            problem = await response.Content.ReadFromJsonAsync<ProblemAnswer>(cancellationToken);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException)
        {
        }

        var field = problem?.Field switch
        {
            "name" => nameof(MatgateConnectionDraft.Name),
            "host" => nameof(MatgateConnectionDraft.Host),
            "port" => nameof(MatgateConnectionDraft.Port),
            "protocol" => nameof(MatgateConnectionDraft.Protocol),
            "userName" => nameof(MatgateConnectionDraft.UserName),
            "domain" => nameof(MatgateConnectionDraft.Domain),
            "password" => nameof(MatgateConnectionDraft.Password),
            "privateKey" => nameof(MatgateConnectionDraft.PrivateKey),
            "url" => nameof(MatgateConnectionDraft.Url),
            "rootPath" => nameof(MatgateConnectionDraft.RootPath),
            "database" => nameof(MatgateConnectionDraft.Database),
            "folder" => nameof(MatgateConnectionDraft.Folder),
            "notes" => nameof(MatgateConnectionDraft.Notes),
            _ => null,
        };
        var message = (response.StatusCode, problem?.Error) switch
        {
            (HttpStatusCode.Forbidden, _) => F("Das darfst du in „{0}“ nicht (dafür braucht es dort die passenden Rechte).", "You may not do that in “{0}” (it needs the right permissions there).", account.Name),
            (HttpStatusCode.NotFound, _) => F("Diese Verbindung gibt es in „{0}“ nicht (mehr).", "This connection does not exist in “{0}” (any more).", account.Name),
            (_, "credential") => CredentialRefusal,
            (_, "invalid") when problem?.Field == "privateKey" => T("Der Server kann diesen privaten Schlüssel nicht lesen.", "The server cannot read this private key."),
            (_, "required") => T("Bitte ausfüllen.", "Please fill in."),
            (_, "too_long") => T("Das ist zu lang.", "That is too long."),
            (_, "invalid") => T("Das ist ungültig.", "That is not valid."),
            (_, "protocol_fixed") => T("Das Protokoll einer Verbindung lässt sich auf dem MatGate-Server nicht ändern.", "The protocol of a connection cannot be changed on the MatGate server."),
            (_, "protocol") => T("Dieses Protokoll nimmt der MatGate-Server nicht an.", "The MatGate server does not take this protocol."),
            _ => F("Der MatGate-Server hat das nicht angenommen ({0}).", "The MatGate server did not accept that ({0}).", (int)response.StatusCode),
        };
        throw new BusinessException(message, field);
    }

    private static async Task RefreshQuietlyAsync(Guid accountId, CancellationToken cancellationToken)
    {
        try
        {
            await RefreshLibraryAsync(accountId, cancellationToken);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Matgate {accountId}: {exception.Message}");
        }
    }

    /// <summary>The account, its device token and the connection there of a connection that runs on Matgate; a message when this computer has them not.</summary>
    internal static (MatgateAccount Account, string Token, Guid ConnectionId) SignedInFor(RemoteConnection connection)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var account = (connection.MatgateAccountId is { } accountId ? Find(accountId) : null)
            ?? throw new BusinessException(T("Der MatGate-Server dieser Verbindung ist auf diesem Computer nicht eingerichtet (Gateway › Verbinden über).", "The MatGate server of this connection is not set up on this computer (Gateway › Connect via)."));
        var token = RequireToken(account, F("Dieser Computer ist bei „{0}“ nicht angemeldet (MatGate-Server › Anmelden).", "This computer is not signed in at “{0}” (MatGate servers › Sign in).", account.Name));
        return (account, token, connection.MatgateConnectionId
            ?? throw new BusinessException(T("Bitte unter „Gateway“ die Verbindung auf dem MatGate-Server wählen.", "Please choose the connection on the MatGate server under “Gateway”.")));
    }

    /// <summary>The same for a call of the window (<see cref="RequireTokenAsync"/>).</summary>
    internal static async Task<(MatgateAccount Account, string Token, Guid ConnectionId)> SignedInForAsync(RemoteConnection connection, CancellationToken cancellationToken)
    {
        if (connection.MatgateAccountId is { } accountId)
        {
            await TokenStore.UnlockAsync(accountId.ToString("D"), SecretKind.Matgate).WaitAsync(cancellationToken);
        }

        return SignedInFor(connection);
    }

    /// <summary>The device token of a signed-in account (for the relay).</summary>
    internal static string? ReadToken(MatgateAccount account) =>
        account.IsSignedIn ? TokenStore.Read(account.Id.ToString("D"), account.ProtectedToken, SecretKind.Matgate) : null;

    /// <summary>The device token for a call; <paramref name="notSignedIn"/> (or a sentence of its own) when this computer is not signed in there.</summary>
    internal static string RequireToken(MatgateAccount account, string? notSignedIn = null) =>
        ReadToken(account) ?? throw new BusinessException(account.IsSignedIn && TokenStore.IsLocked(account.Id.ToString("D"), SecretKind.Matgate)
            ? TokenStore.KeyringLocked
            : notSignedIn ?? F("Bitte zuerst bei „{0}“ anmelden.", "Please sign in at “{0}” first.", account.Name));

    /// <summary>The same for a call of the window: on Linux a closed keyring asks for its password first, and the window goes on meanwhile.</summary>
    internal static async Task<string> RequireTokenAsync(MatgateAccount account, CancellationToken cancellationToken, string? notSignedIn = null)
    {
        await TokenStore.UnlockAsync(account.Id.ToString("D"), SecretKind.Matgate).WaitAsync(cancellationToken);
        return RequireToken(account, notSignedIn);
    }

    /// <summary>Windows' keyboard layout id (KLID) of Matgate's layout names (Matgate's DisplayBridge.KeyboardLayoutId).</summary>
    public static uint KeyboardLayoutId(string? layout) => (layout ?? "").Trim().ToLowerInvariant() switch
    {
        "de-ch-qwertz" => 0x00000807,
        "en-us-qwerty" => 0x00000409,
        "en-gb-qwerty" => 0x00000809,
        "fr-fr-azerty" => 0x0000040C,
        "fr-be-azerty" => 0x0000080C,
        "fr-ch-qwertz" => 0x0000100C,
        "it-it-qwerty" => 0x00000410,
        "es-es-qwerty" => 0x0000040A,
        "es-latam-qwerty" => 0x0000080A,
        "pt-br-qwerty" => 0x00000416,
        "sv-se-qwerty" => 0x0000041D,
        "da-dk-qwerty" => 0x00000406,
        "nb-no-qwerty" => 0x00000414,
        "hu-hu-qwertz" => 0x0000040E,
        "tr-tr-qwerty" => 0x0000041F,
        "ja-jp-qwerty" => 0x00000411,
        _ => 0x00000407,
    };

    internal static HttpClient CreateHttp(string? token = null)
    {
        var handler = HandlerForTests?.Invoke();
        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.DefaultRequestHeaders.UserAgent.ParseAdd(CloudClient.UserAgent);
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return http;
    }

    private static MatgateAccount Require(Guid id) => Find(id) ?? throw new BusinessException(T("Diesen MatGate-Server gibt es nicht mehr.", "This MatGate server no longer exists."));

    private static void ForgetSignIn(Guid id)
    {
        TokenStore.Delete(id.ToString("D"), SecretKind.Matgate);
        MatgateStore.Delete(id);
    }

    // "Labor/Linux" → the folder Linux in Labor, created where missing; "" → no folder.
    private static Guid? EnsureFolder(string path)
    {
        Guid? parent = null;
        foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var existing = LibraryService.Folders().FirstOrDefault(folder => folder.ParentId == parent
                && string.Equals(folder.Name, name, StringComparison.CurrentCultureIgnoreCase));
            parent = (existing ?? LibraryService.SaveFolder(new RemoteFolder { Name = name, ParentId = parent })).Id;
        }

        return parent;
    }

    private sealed record HealthAnswer(
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("app")] string? App,
        [property: JsonPropertyName("version")] string? Version);

    private sealed record MeAnswer([property: JsonPropertyName("features")] IReadOnlyList<string>? Features);

    private sealed record ProblemAnswer(
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("field")] string? Field);
}
