using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>What the server gave a computer that signed in: its device token and who the user is.</summary>
internal sealed record AppSignInResult(string Token, Guid DeviceId, string UserName, string DisplayName);

/// <summary>
/// The sign-in of an app on a Matgate-family server (Matgate's app API), shared by <see cref="MatgateService"/> (<c>client_id=matgate</c>) and
/// <see cref="DeskServers"/> (<c>client_id=matdesk</c>): opens the server's question "… zulassen?" in the browser (<c>/app/authorize</c> with
/// PKCE, back to 127.0.0.1), where the user signs in as always (password, second factor, MatIdentity, Entra); the server sends a one-time
/// code back, which is traded - with the PKCE verifier only this process knows - for the device token (<c>/app/api/token</c>). Waits at
/// most five minutes.
/// </summary>
internal static class AppSignIn
{
    /// <param name="serverUrl">The server, normalised.</param>
    /// <param name="clientId">The app the server is asked to allow.</param>
    /// <param name="appName">The app's name for the page the browser lands on.</param>
    /// <param name="subject">How the messages call the server ("Matgate", "„Support Büro“").</param>
    /// <param name="createHttp">The HTTP client (tests replace its handler).</param>
    /// <param name="openBrowser">Opens the address in the browser.</param>
    public static async Task<AppSignInResult> RunAsync(string serverUrl, string clientId, string appName, string subject, Func<HttpClient> createHttp, Action<string> openBrowser, CancellationToken cancellationToken)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        using var callback = new LoopbackCallback();
        var authorize = $"{serverUrl}/app/authorize?client_id={clientId}"
            + $"&redirect_uri={Uri.EscapeDataString(callback.RedirectUri)}"
            + $"&code_challenge={challenge}&code_challenge_method=S256"
            + $"&state={state}&device={Uri.EscapeDataString(AppInfo.MachineName)}";
        openBrowser(authorize);

        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waiting.CancelAfter(TimeSpan.FromMinutes(5));
        IReadOnlyDictionary<string, string> answer;
        try
        {
            answer = await callback.WaitAsync(appName, F("Fertig – du kannst dieses Fenster schließen und zu {0} zurückkehren.", "Done – you can close this window and go back to {0}.", appName), waiting.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BusinessException(T("Die Anmeldung im Browser wurde nicht abgeschlossen (nach fünf Minuten abgebrochen).", "The sign-in in the browser was not completed (canceled after five minutes)."));
        }

        if (!answer.TryGetValue("state", out var returned) || returned != state)
        {
            throw new BusinessException(T("Die Antwort aus dem Browser passt nicht zu dieser Anmeldung.", "The answer from the browser does not match this sign-in."));
        }

        if (answer.TryGetValue("error", out var error))
        {
            throw new BusinessException(error == "access_denied" ? F("Die Anmeldung wurde bei {0} abgebrochen.", "The sign-in was canceled at {0}.", subject) : F("{0} hat die Anmeldung abgelehnt ({1}).", "{0} declined the sign-in ({1}).", subject, error));
        }

        if (!answer.TryGetValue("code", out var code) || code.Length == 0)
        {
            throw new BusinessException(F("{0} hat keinen Anmeldecode geschickt.", "{0} sent no sign-in code.", subject));
        }

        TokenAnswer token;
        try
        {
            using var http = createHttp();
            using var response = await http.PostAsJsonAsync(serverUrl + "/app/api/token",
                new { code, codeVerifier = verifier, redirectUri = callback.RedirectUri }, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new BusinessException(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? T("Zu viele Anmeldungen in kurzer Zeit – bitte in ein paar Minuten noch einmal.", "Too many sign-ins in a short time – please try again in a few minutes.")
                    : F("{0} hat den Anmeldecode nicht angenommen. Bitte noch einmal anmelden.", "{0} did not accept the sign-in code. Please sign in again.", subject));
            }

            token = await response.Content.ReadFromJsonAsync<TokenAnswer>(cancellationToken) ?? throw new BusinessException(F("{0} hat nicht geantwortet.", "{0} did not answer.", subject));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            throw new BusinessException(F("{0} ist unter {1} nicht erreichbar.", "{0} is not reachable at {1}.", subject, serverUrl));
        }

        if (string.IsNullOrEmpty(token.Token) || token.User is null)
        {
            throw new BusinessException(F("{0} hat keinen Geräteschlüssel geschickt.", "{0} sent no device key.", subject));
        }

        return new AppSignInResult(token.Token, token.DeviceId, token.User.UserName ?? "", token.User.DisplayName ?? "");
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record TokenAnswer(
        [property: JsonPropertyName("token")] string? Token,
        [property: JsonPropertyName("deviceId")] Guid DeviceId,
        [property: JsonPropertyName("user")] TokenUser? User);

    private sealed record TokenUser(
        [property: JsonPropertyName("userName")] string? UserName,
        [property: JsonPropertyName("displayName")] string? DisplayName);
}
