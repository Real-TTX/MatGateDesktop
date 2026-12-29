using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;
using Matgate.Display.Video;

namespace MatGate.Tests;

/// <summary>Matgate's app API from MatGate's side: the sign-in through the browser, the library, taking over, the relay.</summary>
public sealed class MatgateTests
{
    private const string Server = "https://matgate.test";

    /// <summary>Matgate's app API as far as MatGate uses it: /app/api/token, /library, /logout.</summary>
    private sealed class FakeMatgate : HttpMessageHandler
    {
        public const string Token = "mgd_test-token";
        public static readonly Guid DeviceId = Guid.Parse("0d000000-0000-4000-8000-000000000001");
        public string? Challenge { get; set; }
        public string Code { get; } = "one-time-code";
        public bool TokenValid { get; set; } = true;
        public List<string?> IfNoneMatch { get; } = [];
        public int LogoutCalls { get; private set; }

        /// <summary>The version /health answers; null: no answer there.</summary>
        public string? Version { get; set; }

        public MatgateLibrary Library { get; set; } = new()
        {
            Revision = "r1",
            User = new MatgateLibraryUser { UserName = "anna", DisplayName = "Anna Schmidt" },
            Folders = [new() { Path = "Labor", Name = "Labor" }, new() { Path = "Labor/Linux", Name = "Linux", Parent = "Labor" }],
            Connections =
            [
                new() { Id = Guid.Parse("0c000000-0000-4000-8000-000000000001"), Name = "Web", Protocol = "rdp", Host = "web.lab", Port = 3390, UserName = "admin", Domain = "LAB", Folder = "Labor/Linux", KeyboardLayout = "en-us-qwerty", Level = "Connect" },
                new() { Id = Guid.Parse("0c000000-0000-4000-8000-000000000002"), Name = "Shell", Protocol = "ssh", Host = "ssh.lab", Port = 22, UserName = "root", Level = "Connect" },
            ],
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/app/api/token")
            {
                var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
                var verifier = body.GetProperty("codeVerifier").GetString()!;
                var computed = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                if (body.GetProperty("code").GetString() != Code || computed != Challenge || !body.GetProperty("redirectUri").GetString()!.StartsWith("http://127.0.0.1:", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }

                return Json(new { token = Token, deviceId = DeviceId, user = new { userName = "anna", displayName = "Anna Schmidt" } });
            }

            if (path == "/health" && Version is not null)
            {
                return Json(new { status = "ok", app = "matgate", version = Version });
            }

            if (request.Headers.Authorization?.Parameter != Token || !TokenValid)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            switch (path)
            {
                case "/app/api/library":
                    var tag = request.Headers.IfNoneMatch.FirstOrDefault()?.Tag;
                    IfNoneMatch.Add(tag);
                    return tag == "\"" + Library.Revision + "\""
                        ? new HttpResponseMessage(HttpStatusCode.NotModified)
                        : Json(Library);
                case "/app/api/logout":
                    LogoutCalls++;
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case "/app/api/relay/0c000000-0000-4000-8000-000000000001/latency":
                    return Json(new { hostMs = 23.5 });
            }

            // Writing back (stage 3): every request kept as it came; a new or changed connection lands in the library.
            if (path.StartsWith("/app/api/connections", StringComparison.Ordinal))
            {
                var text = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                Writes.Add((request.Method, path, text));
                if (WriteAnswer is { } answer)
                {
                    return answer;
                }

                if (request.Method == HttpMethod.Delete)
                {
                    var gone = Guid.Parse(path[(path.LastIndexOf('/') + 1)..]);
                    Library = Library with { Revision = Library.Revision + "-", Connections = [.. Library.Connections.Where(item => item.Id != gone)] };
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                var body = JsonDocument.Parse(text).RootElement;
                var id = request.Method == HttpMethod.Put ? Guid.Parse(path[(path.LastIndexOf('/') + 1)..]) : Guid.NewGuid();
                // As Matgate: null or not there keeps what is; a password or key only shows as "there is one".
                var before = Library.Connections.FirstOrDefault(existing => existing.Id == id) ?? new MatgateConnectionItem { Id = id, Level = "Manage", CanDelete = true };
                string Text(string name, string old) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : old;
                bool Secret(string name, bool old) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Length > 0 : old;
                var item = before with
                {
                    Name = Text("name", before.Name), Protocol = Text("protocol", before.Protocol), Host = Text("host", before.Host), Folder = Text("folder", before.Folder),
                    UserName = Text("userName", before.UserName), Notes = Text("notes", before.Notes),
                    HasPassword = Secret("password", before.HasPassword), HasPrivateKey = Secret("privateKey", before.HasPrivateKey),
                    HasStoredLogin = Secret("password", before.HasPassword) || Secret("privateKey", before.HasPrivateKey) || before.UsesCredential,
                    IsPrivate = body.TryGetProperty("shared", out var shared) ? shared.ValueKind == JsonValueKind.False : before.IsPrivate,
                };
                Library = Library with { Revision = Library.Revision + "+", Connections = [.. Library.Connections.Where(existing => existing.Id != id), item] };
                return new HttpResponseMessage(request.Method == HttpMethod.Put ? HttpStatusCode.OK : HttpStatusCode.Created)
                {
                    Content = JsonContent.Create(item, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        public List<(HttpMethod Method, string Path, string Body)> Writes { get; } = [];

        /// <summary>Set: the answer to every write (a refusal).</summary>
        public HttpResponseMessage? WriteAnswer { get; set; }

        private static HttpResponseMessage Json(object value) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
    }

    private static MatgateAccount AddAccount() =>
        MatgateService.Save(new MatgateAccount { Name = "Matgate Labor", ServerUrl = Server });

    // The browser: reads the question's address, "allows" and goes back to MatGate's address on this computer.
    private static Action<string> Browser(FakeMatgate matgate, Func<IReadOnlyDictionary<string, string>, string>? answer = null) => url =>
    {
        var query = LoopbackCallback.ParseQuery(new Uri(url).Query.TrimStart('?'));
        Assert.Equal("thixgate", query["client_id"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(AppInfo.MachineName, query["device"]);
        Assert.StartsWith(Server + "/app/authorize?", url, StringComparison.Ordinal);
        matgate.Challenge = query["code_challenge"];
        var back = query["redirect_uri"] + "?" + (answer?.Invoke(query) ?? $"code={matgate.Code}&state={Uri.EscapeDataString(query["state"])}");
        _ = Task.Run(async () =>
        {
            using var http = new HttpClient();
            var page = await http.GetStringAsync(back);
            Assert.Contains("schließen", page, StringComparison.Ordinal);
        });
    };

    [Fact]
    public async Task MatgateTellsHowFarTheHostIsFromIt()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = await MatgateService.SignInAsync(AddAccount().Id, Browser(matgate));
        var connection = new RemoteConnection { Name = "Web", Host = "web.lab", Via = ConnectVia.Matgate, MatgateAccountId = account.Id, MatgateConnectionId = Guid.Parse("0c000000-0000-4000-8000-000000000001") };

        Assert.Equal(TimeSpan.FromMilliseconds(23.5), await MatgateRelay.HostRoundTripAsync(connection));

        // A Matgate without the question (older), or a connection it does not know: nothing to tell, no error.
        Assert.Null(await MatgateRelay.HostRoundTripAsync(connection with { MatgateConnectionId = Guid.NewGuid() }));
        Assert.Null(await MatgateRelay.HostRoundTripAsync(connection with { Via = ConnectVia.Direct, MatgateAccountId = null }));
    }

    [Fact]
    public async Task SignInGoesThroughTheBrowserAndKeepsTheTokenProtected()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();

        var signedIn = await MatgateService.SignInAsync(account.Id, Browser(matgate));

        Assert.True(signedIn.IsSignedIn);
        Assert.Equal((FakeMatgate.DeviceId, "anna", "Anna Schmidt"), (signedIn.DeviceId!.Value, signedIn.UserName, signedIn.DisplayName));
        Assert.Equal(FakeMatgate.Token, MatgateService.ReadToken(signedIn));
        Assert.DoesNotContain(FakeMatgate.Token, File.ReadAllText(AppPaths.SettingsFile));

        await MatgateService.SignOutAsync(account.Id);
        Assert.Equal(1, matgate.LogoutCalls);
        Assert.False(MatgateService.Find(account.Id)!.IsSignedIn);
        Assert.Null(MatgateService.ReadToken(MatgateService.Find(account.Id)!));
    }

    [Fact]
    public async Task ACancelledOrForeignAnswerSignsNobodyIn()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();

        var denied = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.SignInAsync(account.Id,
            Browser(matgate, query => $"error=access_denied&state={Uri.EscapeDataString(query["state"])}")));
        Assert.Contains("abgebrochen", denied.Message, StringComparison.Ordinal);

        var foreign = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.SignInAsync(account.Id,
            Browser(matgate, _ => $"code={matgate.Code}&state=someone-elses")));
        Assert.Contains("passt nicht", foreign.Message, StringComparison.Ordinal);
        Assert.False(MatgateService.Find(account.Id)!.IsSignedIn);
    }

    [Fact]
    public async Task TheLibraryIsKeptAndOnlyReadAgainWhenItChanged()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));

        var library = await MatgateService.RefreshLibraryAsync(account.Id);
        Assert.Equal(["Web", "Shell"], library.Connections.Select(connection => connection.Name));
        Assert.Equal(library, MatgateService.Library(account.Id));

        await MatgateService.RefreshLibraryAsync(account.Id);
        Assert.Equal([null, "\"r1\""], matgate.IfNoneMatch);
        Assert.NotNull(MatgateService.Find(account.Id)!.LibraryFetched);

        // Signed out in Matgate (Konto › Geräte): the next read says so, and this computer forgets the token.
        matgate.TokenValid = false;
        var signedOut = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.RefreshLibraryAsync(account.Id));
        Assert.Contains("nicht mehr angemeldet", signedOut.Message, StringComparison.Ordinal);
        Assert.False(MatgateService.Find(account.Id)!.IsSignedIn);
        Assert.Null(MatgateService.Library(account.Id));
    }

    [Fact]
    public async Task TakingOverCreatesTheFoldersAndConnectsOverMatgate()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));
        await MatgateService.RefreshLibraryAsync(account.Id);
        var web = matgate.Library.Connections[0];

        var taken = MatgateService.TakeOver(account.Id, web.Id);

        Assert.Equal(("Web", ConnectionProtocol.Rdp, "web.lab", 3390, "admin", "LAB"), (taken.Name, taken.Protocol, taken.Host, taken.Port, taken.UserName, taken.Domain));
        Assert.Equal((ConnectVia.Matgate, account.Id, web.Id), (taken.Via, taken.MatgateAccountId!.Value, taken.MatgateConnectionId!.Value));
        Assert.Equal(0x409u, taken.KeyboardLayout);
        Assert.Equal("Labor › Linux", LibraryService.FolderPath(taken.FolderId));
        Assert.Equal(taken.Id, MatgateService.TakeOver(account.Id, web.Id).Id);
        Assert.Single(LibraryService.Connections());

        // A second one into the same folder tree makes no second "Labor".
        MatgateService.TakeOver(account.Id, matgate.Library.Connections[1].Id);
        Assert.Equal(2, LibraryService.Folders().Count);
    }

    [Fact]
    public void AConnectionOverMatgateNamesItsConnectionThere()
    {
        using var data = new TestData();
        var account = AddAccount();
        var connection = new RemoteConnection { Name = "X", Host = "x.lab", Via = ConnectVia.Matgate, MatgateAccountId = account.Id };

        var missing = Assert.Throws<BusinessException>(() => LibraryService.SaveConnection(connection));
        Assert.Equal(nameof(RemoteConnection.MatgateConnectionId), missing.Field);

        var saved = LibraryService.SaveConnection(connection with { MatgateConnectionId = Guid.NewGuid() });
        var direct = LibraryService.SaveConnection(saved with { Via = ConnectVia.Direct });
        Assert.Null(direct.MatgateAccountId);
        Assert.Null(direct.MatgateConnectionId);
    }

    [Fact]
    public void SshOverTheRelayGoesToTheLocalPortAndKeepsTheHostKeyName()
    {
        using var data = new TestData();
        var connection = new RemoteConnection { Name = "Git", Protocol = ConnectionProtocol.Ssh, Host = "git.rz.local", UserName = "git" };

        var arguments = SshLauncher.Arguments(connection, new IPEndPoint(IPAddress.Loopback, 50555));

        Assert.Equal(["-p", "50555", "-o", "HostKeyAlias=git.rz.local", "git@127.0.0.1"], arguments);
        Assert.Equal(["git@git.rz.local"], SshLauncher.Arguments(connection));
    }

    [Fact]
    public async Task TheRelayCarriesTheBytesOfALocalConnectionOverAWebSocket()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));
        var connection = new RemoteConnection
        {
            Name = "Web", Host = "web.lab", Via = ConnectVia.Matgate, MatgateAccountId = account.Id, MatgateConnectionId = Guid.Parse("0c000000-0000-4000-8000-000000000001"),
        };

        // "Matgate": the far end of a WebSocket pair answers every message in upper case.
        var asked = new List<(Uri Uri, string Token)>();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        MatgateRelay.ConnectForTests = async (uri, token, cancellationToken) =>
        {
            asked.Add((uri, token));
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, cancellationToken);
            var far = await listener.AcceptTcpClientAsync(cancellationToken);
            var matgateSide = WebSocket.CreateFromStream(far.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
            _ = Task.Run(async () =>
            {
                var buffer = new byte[1024];
                while (true)
                {
                    var result = await matgateSide.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await matgateSide.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                        return;
                    }

                    var upper = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(buffer, 0, result.Count).ToUpperInvariant());
                    await matgateSide.SendAsync(upper, WebSocketMessageType.Binary, true, CancellationToken.None);
                }
            });
            return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        };

        var local = await MatgateRelay.OpenAsync(connection);
        Assert.Equal(IPAddress.Loopback, local.Address);
        Assert.Equal(new Uri("wss://matgate.test/app/api/relay/0c000000-0000-4000-8000-000000000001"), asked[0].Uri);
        Assert.Equal(FakeMatgate.Token, asked[0].Token);

        using (var engine = new TcpClient())
        {
            await engine.ConnectAsync(local);
            var stream = engine.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes("hello rdp"));
            var buffer = new byte[64];
            var read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("HELLO RDP", Encoding.ASCII.GetString(buffer, 0, read));
        }

        // The first WebSocket was opened before the session (so a refusal shows at once); a second connection gets one of its own.
        using (var again = new TcpClient())
        {
            await again.ConnectAsync(local);
            await again.GetStream().WriteAsync(Encoding.ASCII.GetBytes("vnc"));
            var buffer = new byte[16];
            var read = await again.GetStream().ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("VNC", Encoding.ASCII.GetString(buffer, 0, read));
        }

        Assert.Equal(2, asked.Count);
        Assert.Equal(1, MatgateRelay.OpenCount);
        MatgateRelay.CloseAll();
        Assert.Equal(0, MatgateRelay.OpenCount);
        listener.Stop();
    }

    [Fact]
    public async Task WithoutASignInTheRelayExplainsWhatIsMissing()
    {
        using var data = new TestData();
        var account = AddAccount();
        var connection = new RemoteConnection { Name = "Web", Host = "web.lab", Via = ConnectVia.Matgate, MatgateAccountId = account.Id, MatgateConnectionId = Guid.NewGuid() };

        var problem = await Assert.ThrowsAsync<BusinessException>(() => MatgateRelay.OpenAsync(connection));
        Assert.Contains("nicht angemeldet", problem.Message, StringComparison.Ordinal);

        var target = await Assert.ThrowsAsync<BusinessException>(() => SessionTargets.ResolveAsync(connection, SessionTargets.LoginOf(connection), 0, 0, CancellationToken.None));
        Assert.Equal(problem.Message, target.Message);
    }

    // ---- stage 3: writing back, the session on Matgate ----

    [Fact]
    public async Task WritingBackSendsWhatAConnectionIsNeverAPasswordAndReadsTheLibraryAgain()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));
        await MatgateService.RefreshLibraryAsync(account.Id);

        // The form's checks come first: nothing goes to Matgate.
        var missing = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.SaveConnectionAsync(account.Id, null, new MatgateConnectionDraft { Host = "x" }));
        Assert.Equal(nameof(MatgateConnectionDraft.Name), missing.Field);
        Assert.Empty(matgate.Writes);

        var created = await MatgateService.SaveConnectionAsync(account.Id, null, new MatgateConnectionDraft
        {
            Name = " Neu ", Protocol = ConnectionProtocol.Vnc, Host = "vnc.lab", Domain = "IGNORED", Folder = "Labor\\ Neu /", Shared = false,
        });
        var (method, path, body) = matgate.Writes.Single();
        Assert.Equal((HttpMethod.Post, "/app/api/connections"), (method, path));
        var sent = JsonDocument.Parse(body).RootElement;
        Assert.Equal(("Neu", "vnc", "", "Labor/Neu", false), (sent.GetProperty("name").GetString(), sent.GetProperty("protocol").GetString(),
            sent.GetProperty("domain").GetString(), sent.GetProperty("folder").GetString(), sent.GetProperty("shared").GetBoolean()));
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(MatgateService.Library(account.Id)!.Connections, item => item.Id == created.Id);

        await MatgateService.SaveConnectionAsync(account.Id, created.Id, MatgateConnectionDraft.Of(created) with { Name = "Umbenannt" });
        Assert.Equal((HttpMethod.Put, $"/app/api/connections/{created.Id:D}"), (matgate.Writes[1].Method, matgate.Writes[1].Path));
        Assert.Equal("""{"name":"Umbenannt"}""", matgate.Writes[1].Body); // only what changed
        Assert.Equal("Umbenannt", MatgateService.Library(account.Id)!.Connections.Single(item => item.Id == created.Id).Name);

        await MatgateService.DeleteConnectionAsync(account.Id, created.Id);
        Assert.DoesNotContain(MatgateService.Library(account.Id)!.Connections, item => item.Id == created.Id);

        // Matgate's refusals, at the field they are about.
        matgate.WriteAnswer = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid", field = "host" }) };
        var invalid = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.SaveConnectionAsync(account.Id, null, new MatgateConnectionDraft { Name = "n", Host = "h" }));
        Assert.Equal(nameof(MatgateConnectionDraft.Host), invalid.Field);
        matgate.WriteAnswer = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { error = "forbidden" }) };
        var forbidden = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.DeleteConnectionAsync(account.Id, Guid.NewGuid()));
        Assert.Contains("darfst du", forbidden.Message, StringComparison.Ordinal);
    }

    private const string SecretPassword = " geheim-4711 ";

    // A Matgate of this version, signed in, its library read; "Shell" (SSH) may be edited, with a password stored there.
    private static async Task<(FakeMatgate Matgate, Guid Account, MatgateConnectionItem Shell)> SignedInAsync(string version)
    {
        var matgate = new FakeMatgate { Version = version };
        var shell = matgate.Library.Connections[1] with { Level = "Edit", HasPassword = true, HasStoredLogin = true, Notes = "alt" };
        matgate.Library = matgate.Library with { User = matgate.Library.User with { CanCreatePrivate = true }, Connections = [matgate.Library.Connections[0], shell] };
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));
        await MatgateService.RefreshLibraryAsync(account.Id);
        return (matgate, account.Id, shell);
    }

    [Fact]
    public async Task AChangeSendsOnlyWhatThePersonChangedAlsoWhenTheCopyIsNewerMeanwhile()
    {
        using var data = new TestData();
        var (matgate, account, seen) = await SignedInAsync("0.102.0");

        // Somebody else moved it and changed its address while the form was open; the copy here was read again.
        matgate.Library = matgate.Library with { Revision = "r2", Connections = [matgate.Library.Connections[0], seen with { Host = "neu.lab", Folder = "Labor" }] };
        await MatgateService.RefreshLibraryAsync(account);
        var saved = await MatgateService.SaveConnectionAsync(account, seen.Id, MatgateConnectionDraft.Of(seen) with { UserName = "admin", Port = 0, Notes = " alt " }, seen);

        Assert.Equal("""{"userName":"admin"}""", matgate.Writes.Single().Body);
        Assert.Equal(("neu.lab", "Labor", "admin"), (saved.Host, saved.Folder, saved.UserName));

        // Nothing changed: nothing is sent.
        await MatgateService.SaveConnectionAsync(account, seen.Id, MatgateConnectionDraft.Of(seen), seen);
        Assert.Single(matgate.Writes);

        // Another port, then the protocol's own again (0); a folder and a note taken away ("" removes).
        await MatgateService.SaveConnectionAsync(account, seen.Id, MatgateConnectionDraft.Of(seen) with { Port = 2222 }, seen);
        await MatgateService.SaveConnectionAsync(account, seen.Id, MatgateConnectionDraft.Of(seen) with { Port = 0, Folder = "", Notes = "" }, seen with { Port = 2222, Folder = "Labor" });
        Assert.Equal(["""{"port":2222}""", """{"port":0,"folder":"","notes":""}"""], matgate.Writes.Skip(1).Select(write => write.Body));
    }

    [Fact]
    public async Task AConnectionTakenOverFollowsAChangeMadeHereWhereItWasNotChangedItself()
    {
        using var data = new TestData();
        var (matgate, account, shell) = await SignedInAsync("0.103.0");
        var desktop = matgate.Library.Connections[0];
        var ownShell = MatgateService.TakeOver(account, shell.Id);
        LibraryService.SaveConnection(ownShell with { UserName = "ich", IsFavorite = true });
        var ownDesktop = MatgateService.TakeOver(account, desktop.Id);
        Assert.False(ownDesktop.SessionOnMatgate);

        await MatgateService.SaveConnectionAsync(account, shell.Id, MatgateConnectionDraft.Of(shell) with { Host = "neu.lab", UserName = "admin" }, shell);
        var followed = LibraryService.FindConnection(ownShell.Id)!;
        Assert.Equal(("neu.lab", "ich", true), (followed.Host, followed.UserName, followed.IsFavorite));

        // A password on the server now: the session runs there, nobody is asked for it here.
        await MatgateService.SaveConnectionAsync(account, desktop.Id, MatgateConnectionDraft.Of(desktop) with { Password = SecretPassword }, desktop);
        Assert.True(LibraryService.FindConnection(ownDesktop.Id)!.SessionOnMatgate);
        Assert.Equal(2, LibraryService.Connections().Count);
    }

    [Fact]
    public async Task APasswordAndAKeyGoToMatgateAndAreNeverKeptOrLoggedHere()
    {
        using var data = new TestData();
        var (matgate, account, shell) = await SignedInAsync("0.103.0-nightly");
        Assert.True(MatgateService.TakesLogin(account));
        var draft = MatgateConnectionDraft.Of(shell);
        using var rsa = RSA.Create(2048);
        var key = rsa.ExportRSAPrivateKeyPem();

        var saved = await MatgateService.SaveConnectionAsync(account, shell.Id, draft with { Password = SecretPassword, PrivateKey = key }, shell);
        var sent = JsonDocument.Parse(matgate.Writes.Single().Body).RootElement;
        Assert.Equal(["password", "privateKey"], sent.EnumerateObject().Select(property => property.Name));
        Assert.Equal(SecretPassword, sent.GetProperty("password").GetString()); // not trimmed
        Assert.Equal(key.Trim(), sent.GetProperty("privateKey").GetString()!.Trim());
        Assert.True(saved.HasPassword && saved.HasPrivateKey);

        // "" removes; a new connection takes a password along; a key only where there is one.
        await MatgateService.SaveConnectionAsync(account, shell.Id, draft with { Password = "", PrivateKey = "" }, saved);
        Assert.Equal("""{"password":"","privateKey":""}""", matgate.Writes[1].Body);
        Assert.False(MatgateService.FindConnection(account, shell.Id)!.HasPassword);
        await MatgateService.SaveConnectionAsync(account, null, new MatgateConnectionDraft { Name = "Neu", Host = "neu.lab", Password = SecretPassword, PrivateKey = key });
        var created = JsonDocument.Parse(matgate.Writes[2].Body).RootElement;
        Assert.Equal(SecretPassword, created.GetProperty("password").GetString());
        Assert.False(created.TryGetProperty("privateKey", out _));

        // Nothing of it on this computer: no file (settings, library copy, vault, log), not in the text of a draft.
        var keyLine = key.Split('\n')[1].Trim();
        foreach (var file in Directory.EnumerateFiles(AppPaths.DataDirectory, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var text = await new StreamReader(stream).ReadToEndAsync();
            Assert.DoesNotContain(SecretPassword.Trim(), text, StringComparison.Ordinal);
            Assert.DoesNotContain(keyLine, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("4711", (draft with { Password = SecretPassword }).ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedPasswordOrKeyIsToldAtItsFieldWithoutTheSecret()
    {
        using var data = new TestData();
        var (matgate, account, shell) = await SignedInAsync("0.103.0");
        var draft = MatgateConnectionDraft.Of(shell);
        async Task<BusinessException> Refused(MatgateConnectionDraft change, MatgateConnectionItem? seen = null)
        {
            var problem = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.SaveConnectionAsync(account, shell.Id, change, seen ?? shell));
            Assert.DoesNotContain("4711", problem.Message, StringComparison.Ordinal);
            return problem;
        }

        // Known before anything is sent.
        Assert.Equal(nameof(MatgateConnectionDraft.Password), (await Refused(draft with { Password = new string('x', 1025) })).Field);
        Assert.Equal(nameof(MatgateConnectionDraft.PrivateKey), (await Refused(draft with { PrivateKey = "4711 kein Schlüssel" })).Field);
        var credential = await Refused(draft with { Password = SecretPassword }, shell with { CredentialName = "Admin" });
        Assert.Equal((nameof(MatgateConnectionDraft.Password), true), (credential.Field, credential.Message.Contains("Zugangsdaten", StringComparison.Ordinal)));
        Assert.Empty(matgate.Writes);

        // Matgate's own answers.
        foreach (var (field, error, expected, words) in new[]
        {
            ("password", "credential", nameof(MatgateConnectionDraft.Password), "Zugangsdaten"), ("privateKey", "credential", nameof(MatgateConnectionDraft.PrivateKey), "Zugangsdaten"),
            ("password", "too_long", nameof(MatgateConnectionDraft.Password), "zu lang"), ("privateKey", "invalid", nameof(MatgateConnectionDraft.PrivateKey), "Schlüssel"),
            ("url", "invalid", nameof(MatgateConnectionDraft.Url), "ungültig"), ("rootPath", "too_long", nameof(MatgateConnectionDraft.RootPath), "zu lang"),
            ("database", "too_long", nameof(MatgateConnectionDraft.Database), "zu lang"),
        })
        {
            matgate.WriteAnswer = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error, field }) };
            var problem = await Refused(draft with { Password = SecretPassword });
            Assert.Equal(expected, problem.Field);
            Assert.Contains(words, problem.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnOlderMatgateTakesNoPasswordAndALockedComputerWritesNothing()
    {
        using var data = new TestData();
        var (matgate, account, shell) = await SignedInAsync("0.102.0");
        var draft = MatgateConnectionDraft.Of(shell);
        Assert.False(MatgateService.TakesLogin(account));
        var old = await Assert.ThrowsAsync<BusinessException>(() => MatgateService.SaveConnectionAsync(account, shell.Id, draft with { Password = SecretPassword }, shell));
        Assert.Equal(nameof(MatgateConnectionDraft.Password), old.Field);

        Assert.True(MatgateService.CanCreate(account) && MatgateService.CanEdit(shell));
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        Assert.False(MatgateService.CanCreate(account) || MatgateService.CanEdit(shell) || MatgateService.CanDelete(shell with { CanDelete = true }));
        await Assert.ThrowsAsync<BusinessException>(() => MatgateService.SaveConnectionAsync(account, shell.Id, draft with { Name = "x" }, shell));
        await Assert.ThrowsAsync<BusinessException>(() => MatgateService.DeleteConnectionAsync(account, shell.Id));
        Assert.Empty(matgate.Writes);
    }

    [Fact]
    public void TheListOfAServerSearchesFiltersByFolderAndACopyLeavesTheLoginBehind()
    {
        using var data = new TestData();
        SampleData.Create();
        var id = SampleData.MatgateAccountId;
        string[] Names(string folder, ConnectionQuery? query = null) => [.. MatgateService.Query(id, query ?? new ConnectionQuery(), folder).Items.Select(item => item.Name)];
        Assert.Equal(["ERP Müller", "Git", "Leitstand", "SQL-Server"], Names(""));
        Assert.Equal(["ERP Müller"], Names("Kunden")); // with its sub-folders
        Assert.Equal(["Git", "Leitstand", "SQL-Server"], Names("rechenzentrum"));
        Assert.Equal(["SQL-Server"], Names("", new ConnectionQuery { Search = "sql01" }));
        Assert.Equal(["Kunden", "Kunden/Müller GmbH", "Rechenzentrum"], MatgateService.FolderPaths(id));

        var copy = MatgateService.CopyOf(MatgateService.FindConnection(id, SampleData.MatgateErpId)!);
        Assert.Equal(("ERP Müller (Kopie)", "Kunden/Müller GmbH", "", "", null, null), (copy.Name, copy.Folder, copy.UserName, copy.Domain, copy.Password, copy.PrivateKey));
    }

    [Fact]
    public void AConnectionWhoseLoginOnlyMatgateHasOrThatMayOnlyBeWatchedRunsOnMatgate()
    {
        using var data = new TestData();
        var account = AddAccount();
        var stored = new MatgateConnectionItem { Id = Guid.NewGuid(), Name = "ERP", Protocol = "rdp", Host = "erp", Level = "Connect", HasStoredLogin = true };
        var watched = new MatgateConnectionItem { Id = Guid.NewGuid(), Name = "Leitstand", Protocol = "vnc", Host = "ls", Level = "ReadOnly" };
        var own = new MatgateConnectionItem { Id = Guid.NewGuid(), Name = "Web", Protocol = "rdp", Host = "web", Level = "Connect" };

        Assert.True(MatgateService.AsConnection(account.Id, stored).SessionOnMatgate);
        Assert.True(MatgateService.AsConnection(account.Id, watched).SessionOnMatgate);
        Assert.False(MatgateService.AsConnection(account.Id, own).SessionOnMatgate);
        Assert.Throws<BusinessException>(() => MatgateService.AsConnection(account.Id, watched with { Protocol = "ssh" }));

        // Direct, or SSH: no session on Matgate.
        var saved = LibraryService.SaveConnection(MatgateService.AsConnection(account.Id, stored) with { Id = Guid.NewGuid() });
        Assert.True(saved.SessionOnMatgate);
        Assert.False(LibraryService.SaveConnection(saved with { Via = ConnectVia.Direct }).SessionOnMatgate);
        Assert.False(LibraryService.SaveConnection(saved with { Protocol = ConnectionProtocol.Ssh }).SessionOnMatgate);
    }

    [Fact]
    public async Task ASessionOnMatgateShowsItsPiecesOfTheScreenAnswersItsQuestionsAndPassesKeysOn()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));
        var matgateConnection = Guid.Parse("0c000000-0000-4000-8000-000000000001");
        var connection = new RemoteConnection
        {
            Name = "ERP", Host = "erp", Via = ConnectVia.Matgate, MatgateAccountId = account.Id, MatgateConnectionId = matgateConnection, SessionOnMatgate = true,
        };

        // "Matgate": the server end of a WebSocket pair, driven by the test.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var matgateSide = new TaskCompletionSource<WebSocket>();
        Uri? asked = null;
        MatgateRelay.ConnectForTests = async (uri, token, cancellationToken) =>
        {
            asked = uri;
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, cancellationToken);
            var far = await listener.AcceptTcpClientAsync(cancellationToken);
            matgateSide.SetResult(WebSocket.CreateFromStream(far.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero));
            return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        };

        var host = new RecordingHost();
        await using var screen = (MatgateScreen)await SessionTargets.BackendAsync(connection, SessionTargets.LoginOf(connection), 1280, 720, host, CancellationToken.None);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await matgateSide.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal($"wss://matgate.test/app/api/screen/{matgateConnection:D}?quality=auto&resolution=auto&fitWidth=1280&fitHeight=720", asked!.ToString());

        // Matgate asks for the password first; the answer goes back to Matgate.
        await Send(far, "screen.auth", new() { ["need"] = new System.Text.Json.Nodes.JsonArray("password"), ["username"] = "anna" });
        var auth = await Receive(far);
        Assert.Equal(("screen.auth", "geheim"), (auth.Op, auth.Data["password"]!.GetValue<string>()));

        await Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2, ["watchOnly"] = true, ["colours"] = 32 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(screen.WatchOnly);
        Assert.Contains("Nur ansehen", host.Statuses);

        // A piece of the screen: 2 x 1 pixels at (1, 1).
        var pixels = new byte[] { 1, 2, 3, 0, 4, 5, 6, 0 };
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(pixels);
        }

        await Send(far, "screen.tiles", new() { ["seq"] = 7, ["format"] = "bgrx-zlib", ["x"] = 1, ["y"] = 1, ["width"] = 2, ["height"] = 1, ["screenWidth"] = 4, ["screenHeight"] = 2 }, packed.ToArray());
        var ack = await Receive(far);
        Assert.Equal(("screen.ack", 7L), (ack.Op, ack.Data["seq"]!.GetValue<long>()));
        Assert.Equal((1, 1, 2, 1), host.Dirty.Single());
        byte[]? frame = null;
        Assert.True(screen.WithFrame((bgrx, stride, width, height) => frame = bgrx.Slice(stride + 4, 8).ToArray()));
        Assert.Equal(pixels, frame);

        screen.Input(new() { ["t"] = "k", ["code"] = 30 });
        var input = await Receive(far);
        Assert.Equal(("screen.input", 30), (input.Op, input.Data["code"]!.GetValue<int>()));

        // The clipboard: text copied there arrives here; while watching nothing goes there, else this computer's text goes as screen.clip.set.
        await Send(far, "screen.clip", new() { ["kind"] = "text" }, System.Text.Encoding.UTF8.GetBytes("von dort"));
        for (var wait = 0; wait < 50 && host.Clips.Count == 0; wait++)
        {
            await Task.Delay(20);
        }

        Assert.Equal("von dort", Assert.Single(host.Clips));

        // Matgate's statistics tell how far the remote desktop is from it.
        await Send(far, "screen.stats", new() { ["fps"] = 30, ["rtt"] = 8, ["hostRtt"] = 31.5 });
        for (var wait = 0; wait < 50 && screen.HostRoundTrip is null; wait++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(TimeSpan.FromMilliseconds(31.5), screen.HostRoundTrip);
        screen.Clip("screen.clip.set", new() { ["paste"] = false }, System.Text.Encoding.UTF8.GetBytes("nicht beim Zusehen"));
        await Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2, ["watchOnly"] = false, ["colours"] = 32 });
        for (var wait = 0; wait < 50 && screen.WatchOnly; wait++)
        {
            await Task.Delay(20);
        }

        screen.Clip("screen.clip.set", new() { ["paste"] = false }, System.Text.Encoding.UTF8.GetBytes("von hier"));
        var clip = await ReceiveWithPayload(far);
        Assert.Equal(("screen.clip.set", "von hier"), (clip.Op, System.Text.Encoding.UTF8.GetString(clip.Payload.Span)));

        var running = screen.RunAsync(CancellationToken.None);
        await Send(far, "screen.ended", new() { ["message"] = "Abgemeldet." });
        Assert.Equal("Abgemeldet.", await running.WaitAsync(TimeSpan.FromSeconds(5)));
        listener.Stop();
    }

    private static readonly SemaphoreSlim DecoderGate = new(1, 1);

    /// <summary>Cisco's library, fetched once for every run on this computer.</summary>
    private static async Task<string> DecoderAsync()
    {
        await DecoderGate.WaitAsync();
        try
        {
            return await OpenH264Binary.EnsureAsync(Path.Combine(Path.GetTempPath(), "matgate-tests-openh264"));
        }
        finally
        {
            DecoderGate.Release();
        }
    }

    [Fact]
    public async Task ASessionOnMatgateComesAsVideoAndAPictureMadeSmallerCoversTheWholeDesktop()
    {
        if (!H264Codec.IsSupported)
        {
            return; // Linux: Cisco has no decoder, the tiles stay
        }

        using var data = new TestData();
        H264Codec.LibraryForTests = await DecoderAsync();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));
        var connection = new RemoteConnection
        {
            Name = "ERP", Host = "erp", Via = ConnectVia.Matgate, MatgateAccountId = account.Id, MatgateConnectionId = Guid.NewGuid(), SessionOnMatgate = true, Quality = SessionQuality.Medium,
        };
        UltraLow.Choose(connection.Id, true);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var matgateSide = new TaskCompletionSource<WebSocket>();
        Uri? asked = null;
        MatgateRelay.ConnectForTests = async (uri, _, cancellationToken) =>
        {
            asked = uri;
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, cancellationToken);
            var there = await listener.AcceptTcpClientAsync(cancellationToken);
            matgateSide.SetResult(WebSocket.CreateFromStream(there.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero));
            return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        };

        var host = new RecordingHost();
        await using var screen = (MatgateScreen)await SessionTargets.BackendAsync(connection, SessionTargets.LoginOf(connection), 1280, 720, host, CancellationToken.None);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await matgateSide.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("quality=ultra&", asked!.Query, StringComparison.Ordinal);
        Assert.EndsWith("&picture=h264", asked.Query, StringComparison.Ordinal);
        await Send(far, "screen.ready", new() { ["width"] = 64, ["height"] = 32, ["colours"] = 16 });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));

        // Something that is no video: acknowledged, no picture, and a key picture is asked for.
        await Send(far, "screen.video", new() { ["seq"] = 1, ["key"] = false, ["width"] = 32, ["height"] = 16 }, [0, 0, 0, 1, 0x41, 0x9a, 0x02, 0x03, 0x04]);
        var (first, second) = (await Receive(far), await Receive(far));
        Assert.Equal(["screen.ack", "screen.key"], new[] { first.Op, second.Op }.Order(StringComparer.Ordinal));
        Assert.False(screen.IsVideo);

        // Half the desktop's size, the left half dark, the right half light.
        var luma = new byte[32 * 16];
        for (var i = 0; i < luma.Length; i++)
        {
            luma[i] = (byte)(i % 32 < 16 ? 16 : 235);
        }

        var chroma = new byte[16 * 8];
        Array.Fill(chroma, (byte)128);
        await Send(far, "screen.video", new() { ["seq"] = 2, ["key"] = true, ["width"] = 32, ["height"] = 16 }, new H264PcmStream(32, 16).KeyPicture(luma, chroma, chroma).ToArray());
        var ack = await Receive(far);
        Assert.Equal(("screen.ack", 2L), (ack.Op, ack.Data["seq"]!.GetValue<long>()));
        Assert.True(screen.IsVideo);
        Assert.Equal((0, 0, 64, 32), host.Dirty.Last());
        byte[] row = [];
        Assert.True(screen.WithFrame((bgrx, stride, width, height) =>
        {
            Assert.Equal((64, 32), (width, height)); // the pointer moves in the desktop's size
            row = bgrx.Slice(stride * 20, stride).ToArray();
        }));
        Assert.True(row[4 * 20] < 4 && row[4 * 44] > 251, $"dark {row[4 * 20]}, light {row[4 * 44]}");
    }

    [Fact]
    public void APictureIsStretchedWithoutLosingItsColoursAndWithoutSteps()
    {
        // Two pixels to four: the ends stay, between them it runs over - in every one of the four bytes.
        byte[] small = [0, 200, 40, 255, 200, 0, 80, 255];
        var large = new byte[4 * 2 * 4];
        PictureStretch.Draw(small, 2, 1, large, 4, 2);
        Assert.Equal(small[..4], large[..4]);
        Assert.Equal([50, 150, 50, 255], large[4..8]);
        Assert.Equal([150, 50, 70, 255], large[8..12]);
        Assert.Equal(small[4..], large[12..16]);
        Assert.Equal(large[..16], large[16..]);

        // In bands: the same as one piece would be, no seam (every row grows by the same).
        var (width, height) = (1920, 1080);
        var ramp = new byte[width / 2 * (height / 2) * 4];
        for (var i = 0; i < ramp.Length; i++)
        {
            ramp[i] = (byte)(i / 4 / (width / 2) * 255 / (height / 2));
        }

        var whole = new byte[width * height * 4];
        PictureStretch.Draw(ramp, width / 2, height / 2, whole, width, height);
        for (var y = 1; y < height; y++)
        {
            Assert.InRange(whole[y * width * 4] - whole[(y - 1) * width * 4], 0, 1);
        }
    }

    [Fact]
    public void AnUnknownQualityOfANewerAppIsReadAsAutoAndUltraLowStaysOnThisComputer()
    {
        using var data = new TestData();
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        RemoteConnection Read(string quality) => System.Text.Json.JsonSerializer.Deserialize<RemoteConnection>("{\"Name\":\"a\",\"Quality\":" + quality + "}", options)!;
        Assert.Equal(SessionQuality.Auto, Read("\"Ultra\"").Quality);
        Assert.Equal(SessionQuality.Fast, Read("\"Fast\"").Quality);
        Assert.Equal(SessionQuality.Low, Read("2").Quality);
        Assert.Equal(SessionQuality.Auto, Read("9").Quality);
        Assert.Contains("\"Quality\":\"Fast\"", System.Text.Json.JsonSerializer.Serialize(new RemoteConnection { Quality = SessionQuality.Fast }, options), StringComparison.Ordinal);

        var direct = new RemoteConnection { Name = "a", Host = "b" };
        var onMatgate = direct with { Id = Guid.NewGuid(), Via = ConnectVia.Matgate, SessionOnMatgate = true };
        UltraLow.Choose(direct.Id, true);
        UltraLow.Choose(onMatgate.Id, true);
        Assert.False(UltraLow.IsChosen(direct)); // nobody makes the picture smaller there
        Assert.Equal(H264Codec.IsSupported, UltraLow.IsChosen(onMatgate));
        UltraLow.Choose(onMatgate.Id, false);
        Assert.False(UltraLow.IsChosen(onMatgate));
    }

    [Fact]
    public async Task ASessionOnMatgateSharesTextAndPicturesAndTellsWhenTheSessionTookThem()
    {
        using var data = new TestData();
        var matgate = new FakeMatgate();
        MatgateService.HandlerForTests = () => matgate;
        var account = AddAccount();
        await MatgateService.SignInAsync(account.Id, Browser(matgate));
        var connection = new RemoteConnection
        {
            Name = "ERP", Host = "erp", Via = ConnectVia.Matgate, MatgateAccountId = account.Id, MatgateConnectionId = Guid.NewGuid(), SessionOnMatgate = true,
        };

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var matgateSide = new TaskCompletionSource<WebSocket>();
        MatgateRelay.ConnectForTests = async (_, _, cancellationToken) =>
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, cancellationToken);
            var far = await listener.AcceptTcpClientAsync(cancellationToken);
            matgateSide.SetResult(WebSocket.CreateFromStream(far.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero));
            return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        };

        var host = new RecordingHost();
        await using var screen = (MatgateScreen)await SessionTargets.BackendAsync(connection, SessionTargets.LoginOf(connection), 1280, 720, host, CancellationToken.None);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await matgateSide.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Matgate's engine takes pictures for this connection (RDP): the session view sends them, as the engine's own client.
        Assert.False(screen.ClipImages);
        await Send(far, "screen.ready", new() { ["width"] = 4, ["height"] = 2, ["clipImage"] = "dib", ["clipFiles"] = true });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(screen.ClipImages);
        Assert.False(screen.ClipFiles); // files would need Matgate's download

        screen.Clip("screen.clip.begin", new() { ["id"] = "b1", ["kind"] = "image", ["paste"] = true }, default);
        screen.Clip("screen.clip.chunk", new() { ["id"] = "b1", ["index"] = 0, ["offset"] = 0 }, new byte[] { 40, 0, 0, 0 });
        screen.Clip("screen.clip.end", new() { ["id"] = "b1" }, default);
        var begin = await ReceiveWithPayload(far);
        var chunk = await ReceiveWithPayload(far);
        var end = await ReceiveWithPayload(far);
        Assert.Equal(["screen.clip.begin", "screen.clip.chunk", "screen.clip.end"], new[] { begin.Op, chunk.Op, end.Op });
        Assert.True(begin.Data["paste"]!.GetValue<bool>());
        Assert.Equal(new byte[] { 40, 0, 0, 0 }, chunk.Payload.ToArray());

        // The session took it: the answer reaches the session view (it then counts as agreed, and Ctrl goes down again after a paste).
        await Send(far, "screen.clip.done", new() { ["paste"] = true });
        for (var wait = 0; wait < 50 && !host.Events.Contains("screen.clip.done"); wait++)
        {
            await Task.Delay(20);
        }

        Assert.Contains("screen.clip.done", host.Events);

        // Matgate ends the session at a message over 1 MB from an app: such a text stays here, and the view hears it failed.
        screen.Clip("screen.clip.set", new() { ["paste"] = false }, new byte[MatgateScreen.MaxClipPayload + 1]);
        Assert.Contains("clipfailed", host.States);
        screen.Clip("screen.clip.set", new() { ["paste"] = false }, System.Text.Encoding.UTF8.GetBytes("passt"));
        var set = await ReceiveWithPayload(far);
        Assert.Equal(("screen.clip.set", "passt"), (set.Op, System.Text.Encoding.UTF8.GetString(set.Payload.Span)));

        var running = screen.RunAsync(CancellationToken.None);
        await Send(far, "screen.ended", new() { ["message"] = "Abgemeldet." });
        Assert.Equal("Abgemeldet.", await running.WaitAsync(TimeSpan.FromSeconds(5)));
        listener.Stop();
    }

    private static Task Send(WebSocket socket, string op, System.Text.Json.Nodes.JsonObject data, byte[]? payload = null) =>
        socket.SendAsync(MatgateScreen.Encode(op, data, payload), WebSocketMessageType.Binary, true, CancellationToken.None);

    private static async Task<(string Op, System.Text.Json.Nodes.JsonObject Data)> Receive(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        var (op, data, _) = MatgateScreen.Decode(buffer.AsMemory(0, result.Count));
        return (op, data);
    }

    private static async Task<(string Op, System.Text.Json.Nodes.JsonObject Data, ReadOnlyMemory<byte> Payload)> ReceiveWithPayload(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        return MatgateScreen.Decode(buffer.AsMemory(0, result.Count).ToArray());
    }

    private sealed class RecordingHost : Matgate.Display.IScreenHost
    {
        public List<string> Clips { get; } = [];

        public List<(int X, int Y, int Width, int Height)> Dirty { get; } = [];

        public List<string> Statuses { get; } = [];

        public List<string> States { get; } = [];

        public System.Collections.Concurrent.ConcurrentBag<string> Events { get; } = [];

        void Matgate.Display.IScreenHost.Dirty(int x, int y, int width, int height) => Dirty.Add((x, y, width, height));

        public void Cursor(int hotX, int hotY, int width, int height, ReadOnlySpan<byte> rgba)
        {
        }

        public void CursorHidden(bool hidden)
        {
        }

        public void CursorDefault()
        {
        }

        public void Event(string op, System.Text.Json.Nodes.JsonObject data, ReadOnlyMemory<byte> payload = default)
        {
            Events.Add(op);
            if (op == "screen.clip")
            {
                Clips.Add(System.Text.Encoding.UTF8.GetString(payload.Span));
            }
        }

        public void Status(string state, string? message = null)
        {
            States.Add(state);
            Statuses.Add(message ?? state);
        }

        public Task<Matgate.Display.ScreenCredentials?> AskAsync(string[] need, string userName, string domain, bool failed, CancellationToken cancellationToken) =>
            Task.FromResult<Matgate.Display.ScreenCredentials?>(new Matgate.Display.ScreenCredentials(userName, "geheim", domain));

        public void Audio(ReadOnlySpan<byte> pcm, int rate, int channels)
        {
        }

        public (int Width, int Height) WantedSize() => (0, 0);

        public void Log(string message)
        {
        }
    }
}
