using System.Net.Http.Headers;
using System.Net.Http.Json;
using Mat.Remote.Contracts.Desk;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>What a server answered at <c>/app/api/desk/info</c>: a desk server (with its info) or not (with the reason in words).</summary>
public sealed record DeskServerCheck(DeskInfo? Info, string Message)
{
    public bool IsDeskServer => Info is not null;
}

/// <summary>
/// The desk servers this computer knows (Matgate, MatDesk; Matgate's docs/matdesk-plan.md, step 9.4): the accounts of the
/// connection type "Desk" (Desk-ID @ Konto). An account is found by <c>GET /app/api/desk/info</c> (a server without <c>api &gt;= 1</c> is
/// refused), signed in through the browser (<see cref="AppSignIn"/>: PKCE, back to 127.0.0.1, <c>client_id=matdesk</c> - the Desk-API
/// takes the token of no other app) and kept in the settings; the token lives in the vault (<see cref="TokenStore"/>: DPAPI / Keychain).
/// The session itself is <see cref="MatgateScreen"/> in its desk mode. The policy <c>DisableMatgate</c> covers desk servers too.
/// </summary>
public static class DeskServers
{
    public const string ClientId = "thixdesk"; // the id the servers know this app by (MatPhoto, MatPaper, MatDo, MatBill, MatGate/MatDesk register it): it stays

    private static string NotDesk(string url) => F("Unter {0} antwortet kein Desk-Server (MatGate-Server ab 0.66 oder MatDesk).", "No desk server answers at {0} (MatGate server 0.66 or later, or MatDesk).", url);

    internal static Func<HttpMessageHandler>? HandlerForTests { get; set; }

    public static IReadOnlyList<DeskAccount> Accounts() => SettingsService.Get().DeskAccounts;

    public static DeskAccount? Find(Guid id) => Accounts().FirstOrDefault(account => account.Id == id);

    /// <summary>
    /// The account a Desk connection means on this computer: the one with its id, else - the connection came from another computer, whose account ids
    /// mean nothing here - the one with the same server address; null when this computer has none.
    /// </summary>
    public static DeskAccount? Resolve(Guid? id, string? serverUrl)
    {
        if (id is { } accountId && Find(accountId) is { } known)
        {
            return known;
        }

        var wanted = (serverUrl ?? "").Trim().TrimEnd('/');
        return wanted.Length == 0 ? null : Accounts().FirstOrDefault(account => string.Equals(account.ServerUrl.TrimEnd('/'), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Adds or changes an account: the address is normalised, the server must speak the Desk-API v1 (asked now), the name falls back to the
    /// server's own. Another address ends the sign-in (the token belongs to the old one).
    /// </summary>
    public static async Task<DeskAccount> SaveAsync(DeskAccount account, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        AccessPolicy.EnsureMatgateAllowed();
        var url = NormalizeServerUrl(account.ServerUrl);
        if (Accounts().Any(item => item.Id != account.Id && string.Equals(item.ServerUrl, url, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessException(T("Dieser Desk-Server ist schon eingerichtet.", "This desk server is already set up."), nameof(DeskAccount.ServerUrl));
        }

        var check = await CheckAsync(url, cancellationToken);
        if (check.Info is not { } info)
        {
            throw new BusinessException(check.Message, nameof(DeskAccount.ServerUrl));
        }

        return Store(account with { ServerUrl = url }, info);
    }

    /// <summary>Keeps an account whose server answered <paramref name="info"/> just now (<see cref="ServerSources"/> asks once for both parts).</summary>
    internal static DeskAccount Store(DeskAccount account, DeskInfo info)
    {
        var url = NormalizeServerUrl(account.ServerUrl);
        var name = account.Name.Trim();
        if (name.Length > 80)
        {
            throw new BusinessException(T("Der Name ist zu lang (höchstens 80 Zeichen).", "The name is too long (at most 80 characters)."), nameof(DeskAccount.Name));
        }

        var saved = account with
        {
            Name = name.Length > 0 ? name : info.Name,
            ServerUrl = url,
            Kind = info.Kind,
            Version = info.Version,
            Features = info.Features ?? [],
            LastChecked = AppClock.UtcNow,
            UserName = account.UserName.Trim(),
        };
        if (Find(account.Id) is { } before && !string.Equals(before.ServerUrl, url, StringComparison.OrdinalIgnoreCase) && before.IsSignedIn)
        {
            ForgetSignIn(before.Id);
            saved = saved with { DeviceId = null, ProtectedToken = "", DisplayName = "" };
        }

        SettingsService.UpdateDeskAccounts(list => [.. list.Where(item => item.Id != saved.Id), saved]);
        return saved;
    }

    /// <summary>Removes an account (its token goes with it). Connections that name it stay, and say so when opened.</summary>
    public static void Delete(Guid id)
    {
        AccessPolicy.EnsureConfigurationEditable();
        Require(id);
        ForgetSignIn(id);
        SettingsService.UpdateDeskAccounts(list => [.. list.Where(item => item.Id != id)]);
    }

    /// <summary>Asks a server what it is. Never throws for an unreachable or foreign server: the message says why it does not count.</summary>
    public static async Task<DeskServerCheck> CheckAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var url = NormalizeServerUrl(serverUrl);
        try
        {
            using var http = CreateHttp();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await http.GetAsync(url + DeskApi.InfoPath, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new DeskServerCheck(null, NotDesk(url));
            }

            var info = await response.Content.ReadFromJsonAsync<DeskInfo>(DeskApi.Json, timeout.Token);
            if (info is null || string.IsNullOrWhiteSpace(info.Kind))
            {
                return new DeskServerCheck(null, NotDesk(url));
            }

            if (info.Api < DeskApi.Version)
            {
                return new DeskServerCheck(null, F("Dieser Server spricht die Desk-API {0}; diese App braucht mindestens Version {1}. Bitte den Server aktualisieren.", "This server speaks the Desk API {0}; this app needs at least version {1}. Please update the server.", info.Api, DeskApi.Version));
            }

            return new DeskServerCheck(info, F("{0} {1} ist erreichbar.", "{0} {1} is reachable.", DisplayKind(info.Kind), info.Version));
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException)
        {
            // Something answers, but it is no desk server (a web page, say).
            return new DeskServerCheck(null, NotDesk(url));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new DeskServerCheck(null, F("Der Server ist unter {0} nicht erreichbar.", "The server is not reachable at {0}.", url));
        }
    }

    /// <summary>Checks a saved account again and remembers what it answered (the name stays, kind and version follow the server).</summary>
    public static async Task<DeskServerCheck> RecheckAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var account = Require(id);
        var check = await CheckAsync(account.ServerUrl, cancellationToken);
        if (check.Info is { } info)
        {
            SettingsService.UpdateDeskAccounts(list => [.. list.Select(item => item.Id == id
                ? item with { Kind = info.Kind, Version = info.Version, Features = info.Features ?? [], LastChecked = AppClock.UtcNow }
                : item)]);
        }

        return check;
    }

    /// <summary>"Matgate" or "MatDesk" for the kind a server reports.</summary>
    public static string DisplayKind(string kind) => kind switch
    {
        DeskApi.KindMatgate => T("MatGate-Server", "MatGate server"),
        DeskApi.KindMatDesk => "MatDesk",
        _ => kind.Length > 0 ? kind : T("Desk-Server", "Desk server"),
    };

    /// <summary>The address that opens the account's server in the browser.</summary>
    public static string BrowserAddress(Guid id) => Require(id).ServerUrl + "/";

    /// <summary>
    /// "desk.example.com" or "https://desk.example.com/" to <c>https://desk.example.com</c>. Only https - unencrypted http only for this
    /// computer (the device token and the sessions go over it).
    /// </summary>
    public static string NormalizeServerUrl(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
        {
            throw new BusinessException(T("Bitte die Adresse des Servers eingeben.", "Please enter the address of the server."), nameof(DeskAccount.ServerUrl));
        }

        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "https://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
        {
            throw new BusinessException(T("Das ist keine Adresse (zum Beispiel https://desk.example.com).", "That is not an address (for example https://desk.example.com)."), nameof(DeskAccount.ServerUrl));
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !(uri.IsLoopback || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessException(T("Unverschlüsselte Adressen (http) gehen nur für diesen Computer – bitte https verwenden.", "Unencrypted addresses (http) only work for this computer – please use https."), nameof(DeskAccount.ServerUrl));
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    // ---- Sign-in ----

    /// <summary>Signs this computer in through the browser (<see cref="AppSignIn"/>) and keeps the device token protected.</summary>
    public static async Task<DeskAccount> SignInAsync(Guid id, Action<string> openBrowser, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var account = Require(id);
        var token = await AppSignIn.RunAsync(account.ServerUrl, ClientId, AppInfo.DisplayName, F("„{0}“", "“{0}”", account.Name), () => CreateHttp(), openBrowser, cancellationToken);
        var protectedToken = TokenStore.Save(id.ToString("D"), token.Token, SecretKind.Desk);
        SettingsService.UpdateDeskAccounts(list => [.. list.Select(item => item.Id == id
            ? item with
            {
                DeviceId = token.DeviceId,
                ProtectedToken = protectedToken,
                UserName = token.UserName,
                DisplayName = token.DisplayName,
            }
            : item)]);
        Log.Info($"Desk server {id}: signed in as device {token.DeviceId}.");
        return Require(id);
    }

    /// <summary>Signs this computer out: tells the server (its device goes there too) and forgets the token here.</summary>
    public static async Task SignOutAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var account = Require(id);
        await TokenStore.UnlockAsync(id.ToString("D"), SecretKind.Desk).WaitAsync(cancellationToken);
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
                // Not reachable: the device stays listed on the server until it is removed there; here it is gone.
                Log.Warning($"Desk server {id}: sign-out not delivered ({exception.GetType().Name}).");
            }
        }

        MarkSignedOut(id);
    }

    /// <summary>The server said 401: the device was signed out over there. Forgets the token here; the next use asks to sign in again.</summary>
    internal static void MarkSignedOut(Guid id)
    {
        ForgetSignIn(id);
        SettingsService.UpdateDeskAccounts(list => [.. list.Select(item => item.Id == id
            ? item with { DeviceId = null, ProtectedToken = "", DisplayName = "" }
            : item)]);
    }

    /// <summary>The device token of a signed-in account (for the calls and the screen socket).</summary>
    internal static string? ReadToken(DeskAccount account) =>
        account.IsSignedIn ? TokenStore.Read(account.Id.ToString("D"), account.ProtectedToken, SecretKind.Desk) : null;

    /// <summary>The account and its token for a session; a message when the account is gone or this computer is not signed in there.</summary>
    internal static (DeskAccount Account, string Token) RequireSignedIn(Guid? id, string? serverUrl = null)
    {
        AccessPolicy.EnsureMatgateAllowed();
        var account = Resolve(id, serverUrl)
            ?? throw new BusinessException(string.IsNullOrWhiteSpace(serverUrl)
                ? T("Das Desk-Konto dieser Verbindung ist auf diesem Computer nicht eingerichtet (Server › Server hinzufügen).", "The desk account of this connection is not set up on this computer (Servers › Add server).")
                : F("Der Desk-Server {0} ist auf diesem Computer nicht eingerichtet (Server › Server hinzufügen).", "The desk server {0} is not set up on this computer (Servers › Add server).", serverUrl));
        var token = ReadToken(account) ?? throw new BusinessException(account.IsSignedIn && TokenStore.IsLocked(account.Id.ToString("D"), SecretKind.Desk)
            ? TokenStore.KeyringLocked
            : F("Dieser Computer ist bei „{0}“ nicht angemeldet (Server › Anmelden).", "This computer is not signed in at “{0}” (Servers › Sign in).", account.Name));
        return (account, token);
    }

    /// <summary>The same for a call of the window: on Linux a closed keyring asks for its password first, and the window goes on meanwhile.</summary>
    internal static async Task<(DeskAccount Account, string Token)> RequireSignedInAsync(Guid id, CancellationToken cancellationToken)
    {
        await TokenStore.UnlockAsync(id.ToString("D"), SecretKind.Desk).WaitAsync(cancellationToken);
        return RequireSignedIn(id);
    }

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

    internal static DeskAccount Require(Guid id) => Find(id) ?? throw new BusinessException(T("Diesen Desk-Server gibt es nicht mehr.", "This desk server no longer exists."));

    private static void ForgetSignIn(Guid id) => TokenStore.Delete(id.ToString("D"), SecretKind.Desk);
}
