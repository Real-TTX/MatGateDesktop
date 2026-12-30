using System.Net;
using System.Text.RegularExpressions;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>
/// MatGate against a real Matgate: the app sign-in through Matgate's pages (a browser of HttpClient: sign-in form, "MatGate
/// zulassen", back to 127.0.0.1), the library, real RDP / VNC sessions through Matgate's relay into the test desktop of Matgate
/// (Matgate/tests/desktop), the same as sessions on Matgate (for connections with a password stored in Matgate), and writing a
/// connection back. Opt-in: MATGATE_E2E_MATGATE (address), MATGATE_E2E_MATGATE_USER, MATGATE_E2E_MATGATE_PASSWORD - a test
/// Matgate whose RDP/VNC connections lead to the test desktop (its test credentials: demo / demo-only-pw, VNC demo-pw1; stored in
/// Matgate for the sessions on Matgate) and whose user may create connections.
/// </summary>
public sealed partial class MatgateEndToEndTests
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("MATGATE_E2E_MATGATE");
    private static readonly string User = Environment.GetEnvironmentVariable("MATGATE_E2E_MATGATE_USER") ?? "";
    private static readonly string Password = Environment.GetEnvironmentVariable("MATGATE_E2E_MATGATE_PASSWORD") ?? "";

    [AvaloniaFact]
    public void Signed_in_MatGate_opens_the_library_and_sessions_through_the_relay()
    {
        if (Server is null)
        {
            return; // opt-in
        }

        using var data = new TestData();
        SettingsService.Update(settings => settings with { ConfirmCloseSession = false });
        var account = MatgateService.Save(new MatgateAccount { Name = "Matgate Test", ServerUrl = Server });

        var signIn = MatgateService.SignInAsync(account.Id, url => _ = Task.Run(() => AllowInBrowserAsync(url)));
        Wait(signIn, TimeSpan.FromSeconds(60));
        account = signIn.Result;
        Assert.True(account.IsSignedIn);
        Assert.Equal(User, account.UserName);

        var refresh = MatgateService.RefreshLibraryAsync(account.Id);
        Wait(refresh, TimeSpan.FromSeconds(30));
        var library = refresh.Result;
        Assert.All(library.Connections, item => Assert.Contains(item.Protocol, new[] { "rdp", "vnc", "ssh" }));
        var screens = library.Connections.Where(item => item.Protocol is "rdp" or "vnc").ToList();
        Assert.NotEmpty(screens);

        var vncCredential = CredentialService.Save(new StoredCredential { Name = "VNC", UserName = "vnc" }, "demo-pw1");
        var rdpCredential = CredentialService.Save(new StoredCredential { Name = "Demo", UserName = "demo" }, "demo-only-pw");
        foreach (var item in screens)
        {
            var taken = MatgateService.TakeOver(account.Id, item.Id);
            var connection = LibraryService.SaveConnection(taken with
            {
                CredentialId = item.Protocol == "vnc" ? vncCredential.Id : rdpCredential.Id,
                Resolution = "1280x800",
                SessionOnMatgate = false,
            });
            Assert.Equal(ConnectVia.Matgate, connection.Via);
            Session(connection, item.Name, "relay");
        }

        // Stage 3: the session on Matgate - Matgate signs in with the password only it has, the picture comes as pieces of the screen.
        foreach (var item in screens.Where(item => item.HasStoredLogin))
        {
            var connection = MatgateService.AsConnection(account.Id, item) with { Resolution = "1280x800" };
            Assert.True(connection.SessionOnMatgate);
            Session(connection, item.Name + " (auf Matgate)", "matgate");
        }

        // Stage 3: writing back - create, change, delete; the library follows.
        var create = MatgateService.SaveConnectionAsync(account.Id, null, new MatgateConnectionDraft
        {
            Name = "E2E neu", Protocol = ConnectionProtocol.Rdp, Host = "127.0.0.1", Port = 13389, UserName = "demo", Folder = "Labor/E2E", Shared = false,
        });
        Wait(create, TimeSpan.FromSeconds(15));
        var created = create.Result;
        Assert.Equal(("E2E neu", "Labor/E2E", "Manage"), (created.Name, created.Folder, created.Level));
        Assert.Contains(MatgateService.Library(account.Id)!.Connections, item => item.Id == created.Id);
        var change = MatgateService.SaveConnectionAsync(account.Id, created.Id, MatgateConnectionDraft.Of(created) with { Name = "E2E geaendert" });
        Wait(change, TimeSpan.FromSeconds(15));
        Assert.Equal("E2E geaendert", MatgateService.Library(account.Id)!.Connections.Single(item => item.Id == created.Id).Name);
        Assert.False(MatgateService.Library(account.Id)!.Connections.Single(item => item.Id == created.Id).HasStoredLogin);
        var delete = MatgateService.DeleteConnectionAsync(account.Id, created.Id);
        Wait(delete, TimeSpan.FromSeconds(15));
        Assert.DoesNotContain(MatgateService.Library(account.Id)!.Connections, item => item.Id == created.Id);

        var signOut = MatgateService.SignOutAsync(account.Id);
        Wait(signOut, TimeSpan.FromSeconds(15));
        Assert.False(MatgateService.Find(account.Id)!.IsSignedIn);
    }

    /// <summary>
    /// The picture of a session on a real Matgate as video, in "auto" and "Ultra sparsam": what comes, how much, and that both cover the whole desktop.
    /// The numbers go to MATGATE_SCREENSHOTS/video.txt; something should move on the desktop. MATGATE_E2E_MBIT: over a line that slow.
    /// </summary>
    [AvaloniaFact]
    public void The_picture_of_a_session_on_a_real_Matgate_comes_as_video()
    {
        if (Server is null)
        {
            return; // opt-in
        }

        using var data = new TestData();
        H264Codec.FetchForTests = null; // the real one, from Cisco
        SettingsService.Update(settings => settings with { ConfirmCloseSession = false });
        var megabits = double.TryParse(Environment.GetEnvironmentVariable("MATGATE_E2E_MBIT"), System.Globalization.CultureInfo.InvariantCulture, out var given) ? given : 0;
        using var line = megabits > 0 ? new SlowLine(new Uri(Server), megabits) : null;
        var account = MatgateService.Save(new MatgateAccount { Name = "Matgate Test", ServerUrl = line?.Address ?? Server });
        Wait(MatgateService.SignInAsync(account.Id, url => _ = Task.Run(() => AllowInBrowserAsync(url))), TimeSpan.FromSeconds(60));
        var refresh = MatgateService.RefreshLibraryAsync(account.Id);
        Wait(refresh, TimeSpan.FromSeconds(30));
        var item = refresh.Result.Connections.First(one => one.Protocol == "rdp" && one.HasStoredLogin);
        var connection = LibraryService.SaveConnection(MatgateService.AsConnection(account.Id, item) with { Resolution = "1280x800" });
        var lines = new List<string>();
        foreach (var (name, video, ultra) in new[] { ("tiles", false, false), ("auto", true, false), ("ultra", true, true) })
        {
            SettingsService.Update(settings => settings with { SessionVideo = video });
            UltraLow.Choose(connection.Id, ultra);
            var window = SessionWindow.Show(connection);
            try
            {
                Until(() => window.IsConnected && window.HasPicture, 40);
                Until(() => false, 4);
                var screen = Assert.IsType<MatgateScreen>(window.View.BackendForE2E);
                var (pictures, bytes, start) = (window.View.PicturesForE2E, screen.BytesReceived, DateTime.UtcNow);
                Until(() => false, 12);
                var seconds = (DateTime.UtcNow - start).TotalSeconds;
                lines.Add(FormattableString.Invariant($"{name}: {(window.View.PicturesForE2E - pictures) / seconds:0.0} pictures/s, {(screen.BytesReceived - bytes) * 8 / seconds / 1e6:0.00} Mbit/s, video {screen.IsVideo}"));
                if (Environment.GetEnvironmentVariable("MATGATE_SCREENSHOTS") is { } shots)
                {
                    Directory.CreateDirectory(shots);
                    window.CaptureRenderedFrame()?.Save(Path.Combine(shots, $"video-{name}.png"));
                    File.WriteAllLines(Path.Combine(shots, "video.txt"), lines);
                }

                Assert.Equal(video, screen.IsVideo);
                Assert.Equal((1280, 800), ((int)window.PictureSize.Width, (int)window.PictureSize.Height));
            }
            finally
            {
                window.Close();
                Until(() => false, 1);
            }
        }

        static void Until(Func<bool> done, double seconds)
        {
            for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end && !done();)
            {
                Pump();
            }
        }
    }

    /// <summary>127.0.0.1 in front of the server, its answers no faster than the line given.</summary>
    private sealed class SlowLine : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Uri _server;
        private readonly double _bytesPerSecond;

        public SlowLine(Uri server, double megabits)
        {
            (_server, _bytesPerSecond) = (server, megabits * 125_000);
            _listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _ = Task.Run(AcceptAsync);
        }

        public string Address { get; }

        public void Dispose() => _listener.Dispose();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _ = PassAsync(await _listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception exception) when (exception is System.Net.Sockets.SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // closed
            }
        }

        private async Task PassAsync(System.Net.Sockets.TcpClient near)
        {
            using var far = new System.Net.Sockets.TcpClient { ReceiveBufferSize = 16384 };
            using (near)
            {
                try
                {
                    near.SendBufferSize = 16384;
                    await far.ConnectAsync(_server.Host, _server.Port);
                    await Task.WhenAny(near.GetStream().CopyToAsync(far.GetStream()), SlowlyAsync(far.GetStream(), near.GetStream()));
                }
                catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
                {
                    // one end went away
                }
            }
        }

        private async Task SlowlyAsync(Stream from, Stream to)
        {
            var buffer = new byte[4096];
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var free = 0.0;
            while (await from.ReadAsync(buffer) is var count and > 0)
            {
                free = Math.Max(free, watch.Elapsed.TotalSeconds) + count / _bytesPerSecond;
                if (free - watch.Elapsed.TotalSeconds is var wait and > 0.01)
                {
                    await Task.Delay(TimeSpan.FromSeconds(wait));
                }

                await to.WriteAsync(buffer.AsMemory(0, count));
            }
        }
    }

    /// <summary>Writing back alone, without a test desktop: every kind, the login set, kept and removed (a Matgate from 0.103 on).</summary>
    [AvaloniaFact]
    public void Connections_of_a_real_Matgate_are_created_changed_and_deleted()
    {
        if (Server is null)
        {
            return; // opt-in
        }

        using var data = new TestData();
        var account = MatgateService.Save(new MatgateAccount { Name = "Matgate Test", ServerUrl = Server });
        Wait(MatgateService.SignInAsync(account.Id, url => _ = Task.Run(() => AllowInBrowserAsync(url))), TimeSpan.FromSeconds(60));
        Wait(MatgateService.RefreshLibraryAsync(account.Id), TimeSpan.FromSeconds(30));
        Assert.True(MatgateService.TakesLogin(account.Id));

        var key = System.Security.Cryptography.RSA.Create(2048).ExportRSAPrivateKeyPem();
        foreach (var protocol in Enum.GetValues<ConnectionProtocol>().Where(protocol => protocol is not (ConnectionProtocol.Desk or ConnectionProtocol.Agent)))
        {
            var kind = protocol.KindOf();
            var draft = new MatgateConnectionDraft
            {
                Name = $"E2E {protocol}", Protocol = protocol, Host = "host.example.com", Port = 4711, UserName = "anna", Folder = "E2E/Äpfel", Notes = "Notiz",
                IgnoreCertificate = protocol == ConnectionProtocol.Rdp, Password = "Pa55 wort-äöü ",
                PrivateKey = protocol is ConnectionProtocol.Ssh or ConnectionProtocol.Sftp ? key : null,
                Url = kind == ConnectionKind.Web ? "https://intranet.example.com/a" : "", RootPath = kind == ConnectionKind.Files ? "/daten" : "",
                Database = kind == ConnectionKind.Database ? "shop" : "",
            };
            var create = MatgateService.SaveConnectionAsync(account.Id, null, draft);
            Wait(create, TimeSpan.FromSeconds(15));
            var made = Item(create.Result.Id);
            Assert.True(made.HasPassword, protocol.ToString());
            Assert.Equal(draft.PrivateKey is not null, made.HasPrivateKey);
            Assert.Equal(("E2E/Äpfel", "Notiz", draft.Url, draft.RootPath, draft.Database), (made.Folder, made.Notes, made.Url, made.RootPath, made.Database));

            var renamed = MatgateConnectionDraft.Of(made) with { Name = $"E2E {protocol} neu", Folder = "E2E/Anders" };
            Wait(MatgateService.SaveConnectionAsync(account.Id, made.Id, renamed, made), TimeSpan.FromSeconds(15));
            var changed = Item(made.Id);
            Assert.Equal((renamed.Name, "E2E/Anders", made.Host, made.Port), (changed.Name, changed.Folder, changed.Host, changed.Port));
            Assert.True(changed.HasPassword, "an ordinary change keeps the login");
            Assert.Equal(made.HasPrivateKey, changed.HasPrivateKey);

            Wait(MatgateService.SaveConnectionAsync(account.Id, made.Id, MatgateConnectionDraft.Of(changed) with { Password = "", PrivateKey = changed.HasPrivateKey ? "" : null }, changed), TimeSpan.FromSeconds(15));
            Assert.False(Item(made.Id).HasPassword || Item(made.Id).HasPrivateKey);
            Wait(MatgateService.DeleteConnectionAsync(account.Id, made.Id), TimeSpan.FromSeconds(15));
            Assert.DoesNotContain(MatgateService.Library(account.Id)!.Connections, item => item.Id == made.Id);
        }

        MatgateConnectionItem Item(Guid id) => MatgateService.Library(account.Id)!.Connections.Single(item => item.Id == id);
    }

    // What a person does in the browser: signs in to Matgate, presses "Zulassen"; the browser follows back to MatGate.
    private static async Task AllowInBrowserAsync(string authorizeUrl)
    {
        using var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
        using var browser = new HttpClient(handler);
        var authorize = new Uri(authorizeUrl);
        var login = await browser.PostAsync(new Uri(authorize, "/login"), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = User,
            ["password"] = Password,
            ["returnUrl"] = authorize.PathAndQuery,
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);

        var page = await browser.GetStringAsync(authorize);
        Assert.Contains("data-app-allow", page, StringComparison.Ordinal);
        var fields = HiddenField().Matches(page)
            .GroupBy(match => match.Groups[1].Value)
            .ToDictionary(group => group.Key, group => WebUtility.HtmlDecode(group.First().Groups[2].Value));
        fields["decision"] = "allow";
        var answer = await browser.PostAsync(new Uri(authorize, "/app/authorize"), new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        var back = answer.Headers.Location!;
        Assert.Equal("127.0.0.1", back.Host);
        await browser.GetStringAsync(back);
    }

    private static void Session(RemoteConnection connection, string name, string kind)
    {
        var window = SessionWindow.Show(connection);
        try
        {
            var until = DateTime.UtcNow.AddSeconds(40);
            while (DateTime.UtcNow < until && !(window.IsConnected && window.HasPicture))
            {
                Pump();
            }

            for (var settle = DateTime.UtcNow.AddSeconds(2); DateTime.UtcNow < settle;)
            {
                Pump();
            }

            if (Environment.GetEnvironmentVariable("MATGATE_SCREENSHOTS") is { } shots)
            {
                Directory.CreateDirectory(shots);
                window.CaptureRenderedFrame()?.Save(Path.Combine(shots, $"{kind}-{connection.Protocol}-{connection.EffectivePort}.png"));
            }

            Assert.True(window.IsConnected, $"{name}: not connected: {window.StateText}");
            Assert.True(window.HasPicture, $"{name}: no picture ({window.LastDrawError})");
            Assert.True(window.PictureSize.Width >= 640, $"{name}: picture {window.PictureSize}");
        }
        finally
        {
            window.Close();
        }

        for (var round = 0; round < 20; round++)
        {
            Dispatcher.UIThread.RunJobs();
            RunFor(TimeSpan.FromMilliseconds(25));
        }
    }

    private static void Wait(Task task, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (!task.IsCompleted && DateTime.UtcNow < until)
        {
            Pump();
        }

        Assert.True(task.IsCompleted, "timed out");
        task.GetAwaiter().GetResult();
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        RunFor(TimeSpan.FromMilliseconds(50));
    }

    [GeneratedRegex("""<input type="hidden" name="([^"]+)" value="([^"]*)">""")]
    private static partial Regex HiddenField();
}
