using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Matgate.Agent.Install;
using Matgate.Files;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Tests;

/// <summary>MatGate agents (Matgate 0.107): listed, opened as a screen, files or a terminal, and installed on this computer with one button - against a server in memory.</summary>
public sealed class AgentTests
{
    private const string Server = "https://matgate.test";
    private static readonly Guid AgentId = Guid.Parse("0a000000-0000-4000-8000-000000000001");

    /// <summary>Matgate's app API as far as an agent needs it.</summary>
    private sealed class FakeMatgate : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        public List<(HttpMethod Method, string Path, string Body)> Writes { get; } = [];

        public string[]? Features { get; set; } = ["library", "agent"];

        public MatgateLibraryUser User { get; set; } = new() { UserName = "anna", DisplayName = "Anna", CanCreatePrivate = true };

        public List<MatgateConnectionItem> Connections { get; } = [new() { Id = AgentId, Name = "Werkstatt", Protocol = "agent", Level = "Manage", CanDelete = true }];

        /// <summary>The answer about an agent, as JSON.</summary>
        public string Status { get; set; } = """
            {"online":true,"name":"Werkstatt","machine":"WERK-01","os":"Windows 11","platform":"windows","version":"0.28.0.5","services":[
              {"kind":"screen","id":"screen","title":"Bildschirm","watchOnly":false},{"kind":"files","id":"files","title":"Files"},
              {"kind":"terminal","id":"claude","title":"Claude"},{"kind":"terminal","id":"powershell","title":"PowerShell"},{"kind":"hologram","id":"x","title":"Neu"}]}
            """;

        /// <summary>The files of the agent: path → content (null: a folder).</summary>
        public SortedDictionary<string, byte[]?> Files { get; } = new(StringComparer.Ordinal) { ["/Home"] = null, ["/Home/notiz.txt"] = "hallo"u8.ToArray(), ["/Home/Ablage"] = null };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Asked.Add($"{request.Method} {uri.PathAndQuery}");
            if (uri.AbsolutePath == "/health")
            {
                return Json(new { status = "ok", app = "matgate", version = "0.107.0" });
            }

            if (request.Headers.Authorization?.Parameter != "mgd_test")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            switch (uri.AbsolutePath)
            {
                case "/app/api/library":
                    // An older Matgate does not know the question: no agents.
                    var withAgents = Features is not null && uri.Query == "?agents=1";
                    return Json(new MatgateLibrary { Revision = Guid.NewGuid().ToString("N"), User = User, Connections = [.. Connections.Where(item => withAgents || item.Protocol != "agent")] });
                case "/app/api/me":
                    return Features is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(new { features = Features });
            }

            if (uri.AbsolutePath.StartsWith("/app/api/agent/", StringComparison.Ordinal))
            {
                return Connections.Any(item => uri.AbsolutePath.EndsWith(item.Id.ToString("D"), StringComparison.Ordinal))
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Status, Encoding.UTF8, "application/json") }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (uri.AbsolutePath.StartsWith($"/app/api/files/{AgentId:D}/", StringComparison.Ordinal))
            {
                return await FilesAsync(uri, request, cancellationToken);
            }

            if (uri.AbsolutePath.StartsWith("/app/api/connections", StringComparison.Ordinal))
            {
                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                Writes.Add((request.Method, uri.AbsolutePath, body));
                var id = request.Method == HttpMethod.Post ? Guid.NewGuid() : Guid.Parse(uri.AbsolutePath.Split('/')[^1]);
                var before = Connections.FirstOrDefault(item => item.Id == id);
                Connections.RemoveAll(item => item.Id == id);
                if (request.Method == HttpMethod.Delete)
                {
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                var sent = JsonNode.Parse(body)!.AsObject();
                var item = (before ?? new MatgateConnectionItem { Id = id, Level = "Manage", CanDelete = true }) with
                {
                    Name = sent["name"]?.GetValue<string>() ?? before!.Name,
                    Protocol = sent["protocol"]?.GetValue<string>() ?? before!.Protocol,
                    HasPassword = true,
                };
                Connections.Add(item);
                return Json(item, before is null ? HttpStatusCode.Created : HttpStatusCode.OK);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        // The file manager of an agent as Matgate has it: list, download, upload, mkdir, rename (stays in its folder), move, delete.
        private async Task<HttpResponseMessage> FilesAsync(Uri uri, HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(uri.Query.Replace("?path=", "", StringComparison.Ordinal));
            switch (uri.Segments[^1])
            {
                case "list" when path != "/" && !Files.ContainsKey(path):
                    return Json(new { code = "notFound", error = "gone" }, HttpStatusCode.NotFound);
                case "list":
                    var inside = path.TrimEnd('/') + "/";
                    return Json(new
                    {
                        path,
                        parentPath = "/",
                        entries = Files.Where(file => file.Key.StartsWith(inside, StringComparison.Ordinal) && !file.Key[inside.Length..].Contains('/'))
                            .Select(file => new { name = file.Key[inside.Length..], path = file.Key, isDirectory = file.Value is null, size = (long?)file.Value?.Length, modifiedAt = DateTimeOffset.UnixEpoch }),
                        readOnly = false,
                    });
                case "download":
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Files[path]!) };
                case "upload":
                    var form = await request.Content!.ReadAsMultipartAsync(cancellationToken);
                    Files[$"{form["path"].Text}/{form["file"].FileName}"] = form["file"].Bytes;
                    Assert.Equal("1", form["overwrite"].Text);
                    return Json(new { ok = true });
            }

            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            string Text(string name) => body[name]!.GetValue<string>();
            string First() => body["paths"]![0]!.GetValue<string>();
            void Carry(string from, string to)
            {
                Files[to] = Files[from];
                Files.Remove(from);
            }

            switch (uri.Segments[^1])
            {
                case "mkdir" when Files.ContainsKey($"{Text("path")}/{Text("name")}"):
                    return Json(new { code = "exists", error = "exists" }, HttpStatusCode.Conflict);
                case "mkdir":
                    Files[$"{Text("path")}/{Text("name")}"] = null;
                    break;
                case "rename":
                    Carry(Text("path"), Text("path")[..(Text("path").LastIndexOf('/') + 1)] + Text("name"));
                    break;
                case "move":
                    Carry(First(), Text("destinationPath") + First()[First().LastIndexOf('/')..]);
                    break;
                case "delete" when First() == "/Home":
                    return Json(new { code = "readOnly", error = "no" }, HttpStatusCode.Forbidden);
                case "delete":
                    Files.Remove(First());
                    break;
            }

            return Json(new { ok = true });
        }

        private static HttpResponseMessage Json<T>(T value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = JsonContent.Create(value, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
    }

    private static async Task<(MatgateAccount Account, FakeMatgate Matgate)> SignedInAsync(Action<FakeMatgate>? prepare = null)
    {
        var matgate = new FakeMatgate();
        prepare?.Invoke(matgate);
        MatgateService.HandlerForTests = () => matgate;
        var account = MatgateService.Save(new MatgateAccount { Name = "Büro", ServerUrl = Server });
        var token = TokenStore.Save(account.Id.ToString("D"), "mgd_test", SecretKind.Matgate);
        SettingsService.UpdateMatgateAccounts(list => [.. list.Select(item => item with { ProtectedToken = token, DeviceId = Guid.NewGuid() })]);
        await MatgateService.RefreshLibraryAsync(account.Id);
        return (MatgateService.Find(account.Id)!, matgate);
    }

    private static RemoteConnection AgentOf(MatgateAccount account) => MatgateService.AsConnection(account.Id, MatgateService.FindConnection(account.Id, AgentId)!);

    [Fact]
    public async Task AgentsAreInTheLibraryOfAServerThatKnowsThemAndOnlyThere()
    {
        using var data = new TestData();
        var (account, matgate) = await SignedInAsync();

        Assert.True(account.HasAgents);
        var item = Assert.Single(MatgateService.Library(account.Id)!.Connections);
        Assert.Equal(ConnectionProtocol.Agent, item.ProtocolKind);
        Assert.Contains(LibraryService.Tree("Werkstatt", new HashSet<Guid>()), row => row.MatgateItem?.Id == AgentId);
        Assert.Equal(AgentId, Assert.Single(MatgateService.Query(account.Id, new ConnectionQuery { Protocol = ConnectionProtocol.Agent }, "").Items).Id);

        // Never in the own library or the cloud: a version that does not know the word could not read it.
        Assert.Throws<BusinessException>(() => MatgateService.TakeOver(account.Id, AgentId));
        Assert.Throws<BusinessException>(() => LibraryService.SaveConnection(AgentOf(account)));
        Assert.Empty(LibraryService.Connections());

        // An older server: no agents, no button, everything else as it was.
        matgate.Features = null;
        SettingsService.UpdateMatgateAccounts(list => [.. list.Select(entry => entry with { Features = [] })]);
        await MatgateService.RefreshLibraryAsync(account.Id);
        Assert.False(MatgateService.Find(account.Id)!.HasAgents);
        Assert.Empty(MatgateService.Library(account.Id)!.Connections);
        Assert.False(AgentSetup.IsOffered(account.Id));
    }

    [Fact]
    public async Task AnAgentOpensItsScreenElseItsFilesElseATerminal()
    {
        using var data = new TestData();
        var (account, matgate) = await SignedInAsync();
        var agent = AgentOf(account);

        var screen = await MatgateAgents.OpenAsync(agent);
        Assert.Equal((ConnectionKind.Screen, "Werkstatt", true), (screen.Kind, screen.Name, screen.SessionOnMatgate));
        Assert.Equal(("windows", "WERK-01", 4), (screen.Agent!.Status.Platform, screen.Agent.Status.Machine, screen.Agent.Status.Services.Count));

        var files = await MatgateAgents.OpenAsync(agent, ConnectionKind.Files);
        Assert.Equal((ConnectionKind.Files, "Werkstatt · Dateien"), (files.Kind, files.Name));
        var terminal = MatgateAgents.With(files, files.Agent!.Status, files.Agent.Status.Services[3]);
        Assert.Equal((ConnectionKind.Terminal, "Werkstatt · PowerShell"), (terminal.Kind, terminal.Name));

        // One session for each, the same one again: a terminal comes back to what runs in it.
        Assert.Equal(3, new[] { screen.Id, files.Id, terminal.Id }.Distinct().Count());
        Assert.Equal(screen.Id, (await MatgateAgents.OpenAsync(agent)).Id);

        // Only what this user may open.
        matgate.Status = """{"online":true,"platform":"linux","services":[{"kind":"terminal","id":"shell","title":"Shell"}]}""";
        Assert.Equal(ConnectionKind.Terminal, (await MatgateAgents.OpenAsync(agent)).Kind);
        Assert.Equal("„Werkstatt“ gibt keine Dateien frei.", (await Assert.ThrowsAsync<BusinessException>(() => MatgateAgents.OpenAsync(agent, ConnectionKind.Files))).Message);
        matgate.Status = """{"online":true,"services":[]}""";
        Assert.Contains("nichts an", (await Assert.ThrowsAsync<BusinessException>(() => MatgateAgents.OpenAsync(agent))).Message, StringComparison.Ordinal);

        matgate.Status = """{"online":false,"offline":"notConnected","services":[]}""";
        Assert.Equal("„Werkstatt“ ist nicht verbunden. Ist der Computer an?", (await Assert.ThrowsAsync<BusinessException>(() => MatgateAgents.OpenAsync(agent))).Message);
        matgate.Connections.Clear();
        Assert.Contains("gibt es in „Büro“ nicht", (await Assert.ThrowsAsync<BusinessException>(() => MatgateAgents.OpenAsync(agent))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFilesOfAnAgentAreReadWrittenRenamedMovedAndDeletedThroughMatgate()
    {
        using var data = new TestData();
        var (account, matgate) = await SignedInAsync();
        var session = await FileSession.OpenAsync(await MatgateAgents.OpenAsync(AgentOf(account), ConnectionKind.Files), (_, _, _) => throw new InvalidOperationException("asks for no login"), CancellationToken.None);
        var folder = Path.Combine(data.Folder, "hier");
        Directory.CreateDirectory(folder);

        Assert.Equal("Home", Assert.Single((await session.ListAsync("/", CancellationToken.None)).Entries).Name);
        Assert.Equal(["Ablage", "notiz.txt"], (await session.ListAsync("/Home", CancellationToken.None)).Entries.Select(entry => entry.Name).Order());

        await session.Store.UploadAsync("/Home", new MemoryStream("grüße"u8.ToArray()), "Übersicht 1.txt", CancellationToken.None);
        Assert.Equal("grüße"u8.ToArray(), matgate.Files["/Home/Übersicht 1.txt"]);
        using (var reader = new StreamReader((await session.Store.DownloadAsync("/Home/Übersicht 1.txt", CancellationToken.None)).Content))
        {
            Assert.Equal("grüße", await reader.ReadToEndAsync());
        }

        await session.CreateFolderAsync("/Home", "Neu", CancellationToken.None);
        await session.CreateFileAsync("/Home/Neu", "leer.txt", CancellationToken.None);
        Assert.Empty(matgate.Files["/Home/Neu/leer.txt"]!);
        Assert.Equal("Diesen Namen gibt es hier schon.", (await Assert.ThrowsAsync<BusinessException>(() => session.CreateFolderAsync("/Home", "Neu", CancellationToken.None))).Message);
        await Assert.ThrowsAsync<BusinessException>(() => session.CreateFileAsync("/Home", "notiz.txt", CancellationToken.None));
        Assert.Equal("hallo"u8.ToArray(), matgate.Files["/Home/notiz.txt"]); // stays as it was

        Assert.True(await session.Store.RenameAsync("/Home/notiz.txt", "/Home/merken.txt", CancellationToken.None));
        Assert.True(await session.Store.RenameAsync("/Home/merken.txt", "/Home/Ablage/merken.txt", CancellationToken.None));
        Assert.False(await session.Store.RenameAsync("/Home/Ablage/merken.txt", "/Home/anders.txt", CancellationToken.None)); // both at once: copied
        Assert.True(matgate.Files.ContainsKey("/Home/Ablage/merken.txt"));
        await session.Store.DeleteAsync("/Home/Ablage/merken.txt", CancellationToken.None);
        Assert.False(matgate.Files.ContainsKey("/Home/Ablage/merken.txt"));

        Assert.Equal(RemoteFileFailure.Denied, (await Assert.ThrowsAsync<RemoteFileException>(() => session.Store.DeleteAsync("/Home", CancellationToken.None))).Failure);
        Assert.Equal(RemoteFileFailure.NotFound, (await Assert.ThrowsAsync<RemoteFileException>(() => session.Store.ListAsync("/weg", CancellationToken.None))).Failure);
    }

    [Fact]
    public async Task ATerminalOfAnAgentCarriesBytesItsSizeAndItsEnd()
    {
        using var data = new TestData();
        var (account, _) = await SignedInAsync();
        var status = await MatgateAgents.StatusAsync(account.Id, AgentId);
        var connection = MatgateAgents.With(AgentOf(account), status, status.Services[3]);
        using var pair = new SocketPair();

        await using var terminal = new AgentTerminal(connection);
        var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
        terminal.Received += bytes => output.Enqueue(Encoding.UTF8.GetString(bytes));
        var connecting = terminal.ConnectAsync(100, 30, CancellationToken.None);
        var far = await pair.Far.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal($"wss://matgate.test/app/api/agent/{AgentId:D}/terminal?plugin=powershell&session={connection.Id:N}&cols=100&rows=30", pair.Asked!.ToString());

        // What was there comes before "ready", into an empty terminal.
        await far.SendAsync("PS C:\\> "u8.ToArray(), WebSocketMessageType.Binary, true, CancellationToken.None);
        await Tell(far, """{"type":"ready","session":"x","attached":true}""");
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["\u001bc", "PS C:\\> "], output);

        terminal.Send("dir\r"u8);
        terminal.Resize(120, 40);
        Assert.Equal((WebSocketMessageType.Binary, "dir\r"), await Next(far));
        Assert.Equal((WebSocketMessageType.Text, """{"type":"resize","cols":120,"rows":40}"""), await Next(far));

        var running = terminal.RunAsync(CancellationToken.None);
        await Tell(far, """{"type":"exit","code":0}""");
        Assert.Null(await running.WaitAsync(TimeSpan.FromSeconds(5)));

        // One that cannot start says why; one whose agent goes away as well.
        using var refused = new SocketPair();
        await using var second = new AgentTerminal(connection);
        var failing = second.ConnectAsync(80, 24, CancellationToken.None);
        await Tell(await refused.Far.WaitAsync(TimeSpan.FromSeconds(5)), """{"type":"error","message":"PowerShell fehlt."}""");
        Assert.Equal("PowerShell fehlt.", (await Assert.ThrowsAsync<BusinessException>(() => failing.WaitAsync(TimeSpan.FromSeconds(5)))).Message);

        using var gone = new SocketPair();
        await using var third = new AgentTerminal(connection);
        var starting = third.ConnectAsync(80, 24, CancellationToken.None);
        await Tell(await gone.Far.WaitAsync(TimeSpan.FromSeconds(5)), """{"type":"ready"}""");
        await starting.WaitAsync(TimeSpan.FromSeconds(5));
        await Tell(await gone.Far, """{"type":"lost"}""");
        Assert.Equal("Der Agent ist nicht mehr verbunden.", await third.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task TheScreenOfAnAgentHasItsMonitorsAndTakesInputAsTheAgentWantsIt()
    {
        using var data = new TestData();
        var (account, _) = await SignedInAsync();
        var connection = await MatgateAgents.OpenAsync(AgentOf(account));
        using var pair = new SocketPair();
        var host = new Host();

        await using var screen = (MatgateScreen)await SessionTargets.BackendAsync(connection, SessionTargets.LoginOf(connection), 1280, 720, host, CancellationToken.None);
        var connecting = screen.ConnectAsync(CancellationToken.None);
        var far = await pair.Far.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal($"wss://matgate.test/app/api/agent/{AgentId:D}/screen?quality=auto&resolution=native&picture=tiles", pair.Asked!.ToString());
        JsonArray Two() =>
        [
            new JsonObject { ["index"] = 0, ["name"] = "A", ["width"] = 1920, ["height"] = 1080, ["primary"] = true, ["left"] = 0, ["top"] = 0 },
            new JsonObject { ["index"] = 1, ["name"] = "B", ["width"] = 1280, ["height"] = 1024, ["primary"] = false, ["left"] = 1920, ["top"] = 0 },
        ];
        await Tell(far, "screen.ready", new() { ["width"] = 1920, ["height"] = 1080, ["watchOnly"] = false, ["monitor"] = 0, ["monitors"] = Two(), ["allMonitors"] = true, ["input"] = "ok" });
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(screen.InputBlocked);
        Assert.Equal((2, 0, true), (screen.Monitors.List.Count, screen.Monitors.Shown, screen.Monitors.OffersAll));

        screen.ShowMonitor(AgentMonitors.All);
        var config = await NextFrame(far);
        Assert.Equal(("screen.config", -2), (config.Op, config.Data["monitor"]!.GetValue<int>()));

        // Down and extended as true and false: an agent drops an input whose flags are numbers.
        screen.Input(new() { ["t"] = "k", ["s"] = 30.0, ["e"] = 0.0, ["d"] = 1.0 });
        var key = await NextFrame(far);
        Assert.Equal((true, false), (key.Data["d"]!.GetValue<bool>(), key.Data["e"]!.GetValue<bool>()));

        // The size is the other computer's: nothing is asked for.
        screen.Resize(800, 600);
        screen.Input(new() { ["t"] = "r" });
        Assert.Equal("screen.input", (await NextFrame(far)).Op);

        await Tell(far, "screen.cursor", new() { ["x"] = 3, ["y"] = 4 }, [1, 2, 3]);
        await Tell(far, "screen.status", new() { ["state"] = "nosound" });
        await Until(() => host.Told.Contains("Ton gibt es von dort nicht."));
        Assert.Contains("screen.cursor 3", host.Told);

        // A Mac whose person has not allowed mouse and keyboard yet: that is said, and nothing about the sound in its place.
        await Tell(far, "screen.ready", new() { ["width"] = 1920, ["height"] = 1080, ["input"] = "blocked" });
        await Until(() => host.Told.Contains(MatgateAgents.InputBlockedText));
        Assert.True(screen.InputBlocked);
        await Tell(far, "screen.status", new() { ["state"] = "nosound" });
        await Tell(far, "screen.cursor", new() { ["x"] = 5, ["y"] = 6 }, [1, 2, 3, 4, 5]);
        await Until(() => host.Told.Contains("screen.cursor 5"));
        Assert.Single(host.Told, said => said == "Ton gibt es von dort nicht.");
    }

    [Fact]
    public async Task OneButtonInstallsTheAgentAndCreatesItsConnectionWithAPasswordNobodySees()
    {
        using var data = new TestData();
        using var setup = new SetupStage(data);
        var (account, matgate) = await SignedInAsync();
        if (AgentPackage.Platform is null)
        {
            Assert.False(AgentSetup.IsInstalledFor(account.Id)); // Linux: the agent's own setup
            return;
        }

        Assert.True(AgentSetup.IsOffered(account.Id));
        string? token = null;
        setup.Run = (program, arguments) =>
        {
            Assert.Equal(setup.Program, File.ReadAllBytes(program));
            var file = arguments[arguments.ToList().IndexOf("--token-file") + 1];
            token = File.ReadAllText(file);
            Assert.DoesNotContain(token, string.Join(' ', arguments), StringComparison.Ordinal);
            Assert.Equal(["setup", "--mode", "system", "--matgate-url", Server, "--name", AgentSetup.ComputerName], arguments.Take(7));
            Assert.Contains("127.0.0.1", arguments);
            setup.Install();
            return 0;
        };

        Assert.True(await AgentSetup.InstallAsync(account.Id));

        var write = Assert.Single(matgate.Writes);
        var body = JsonNode.Parse(write.Body)!;
        Assert.Equal((HttpMethod.Post, "agent", token, false), (write.Method, body["protocol"]!.GetValue<string>(), body["password"]!.GetValue<string>(), body["shared"]!.GetValue<bool>()));
        Assert.Equal(64, token!.Length);
        Assert.Empty(Directory.GetFiles(AppPaths.SecretFileDirectory));
        Assert.DoesNotContain(Directory.EnumerateFiles(data.Folder, "*", SearchOption.AllDirectories), file => ReadShared(file).Contains(token, StringComparison.Ordinal));
        Assert.True(AgentSetup.IsInstalledFor(account.Id));
        Assert.False(AgentSetup.IsOffered(account.Id));

        // There is one now: it is not touched.
        Assert.Equal("Auf diesem Computer ist schon ein MatGate Agent installiert.", (await Assert.ThrowsAsync<BusinessException>(() => AgentSetup.InstallAsync(account.Id))).Message);

        // Removed: the agent here and its connection there.
        var mine = MatgateService.Library(account.Id)!.Connections.Single(item => item.Name == AgentSetup.ComputerName).Id;
        setup.Run = (program, arguments) =>
        {
            Assert.Equal((setup.Installed, "uninstall"), (program, Assert.Single(arguments)));
            // as the real one: gone a moment after it ended
            _ = Task.Delay(100).ContinueWith(_ => File.Delete(setup.Installed), TaskScheduler.Default);
            return 0;
        };
        await AgentSetup.RemoveAsync(account.Id);
        Assert.False(File.Exists(setup.Installed));
        Assert.Equal((HttpMethod.Delete, $"/app/api/connections/{mine:D}"), (matgate.Writes[^1].Method, matgate.Writes[^1].Path));
        Assert.True(AgentSetup.IsOffered(account.Id));
        Assert.Null(SettingsService.Get().Agent);
    }

    [Fact]
    public async Task WithoutAdministratorRightsOrAfterAFailureNoConnectionStaysBehind()
    {
        using var data = new TestData();
        using var setup = new SetupStage(data);
        var (account, matgate) = await SignedInAsync();
        if (AgentPackage.Platform is null)
        {
            Assert.Contains("kein", (await Assert.ThrowsAsync<BusinessException>(() => AgentSetup.InstallAsync(account.Id))).Message, StringComparison.Ordinal);
            return;
        }

        setup.Run = (_, _) => throw new AgentElevationDeclinedException("nein", "no");
        Assert.Contains("Administratorrechte", (await Assert.ThrowsAsync<BusinessException>(() => AgentSetup.InstallAsync(account.Id))).Message, StringComparison.Ordinal);
        Assert.Equal([HttpMethod.Post, HttpMethod.Delete], matgate.Writes.Select(write => write.Method));
        Assert.Equal(AgentId, Assert.Single(matgate.Connections).Id);
        Assert.Null(SettingsService.Get().Agent);

        // A setup that stopped halfway leaves its program: it can be removed.
        setup.Run = (_, _) =>
        {
            setup.Install();
            return 1;
        };
        Assert.Contains("Fehler 1", (await Assert.ThrowsAsync<BusinessException>(() => AgentSetup.InstallAsync(account.Id))).Message, StringComparison.Ordinal);
        Assert.Equal(AgentId, Assert.Single(matgate.Connections).Id);
        Assert.True(AgentSetup.IsInstalledFor(account.Id));

        // Taken off in Windows since: the button installs again. Installed, but not at the server yet: said so, nothing undone.
        File.Delete(setup.Installed);
        matgate.Status = """{"online":false,"offline":"notConnected","services":[]}""";
        setup.Run = (_, _) =>
        {
            setup.Install();
            return ElevatedAgent.SetupNotAnswering;
        };
        Assert.False(await AgentSetup.InstallAsync(account.Id));
        Assert.Equal(2, matgate.Connections.Count);

        // Once more after that: its connection stays the one it was and gets the new password.
        File.Delete(setup.Installed);
        matgate.Writes.Clear();
        Assert.False(await AgentSetup.InstallAsync(account.Id));
        var change = Assert.Single(matgate.Writes);
        Assert.Equal((HttpMethod.Put, "password"), (change.Method, Assert.Single(JsonNode.Parse(change.Body)!.AsObject()).Key));

        // Who may not create connections there gets no button.
        matgate.User = matgate.User with { CanCreatePrivate = false };
        File.Delete(setup.Installed);
        await MatgateService.RefreshLibraryAsync(account.Id);
        Assert.False(AgentSetup.IsOffered(account.Id));
    }

    private static string ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.Latin1);
        return reader.ReadToEnd();
    }

    private static Task Tell(WebSocket socket, string json) => socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    private static Task Tell(WebSocket socket, string op, JsonObject data, byte[]? payload = null) =>
        socket.SendAsync(MatgateScreen.Encode(op, data, payload), WebSocketMessageType.Binary, true, CancellationToken.None);

    private static async Task<(WebSocketMessageType Type, string Text)> Next(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        return (result.MessageType, Encoding.UTF8.GetString(buffer, 0, result.Count));
    }

    private static async Task<(string Op, JsonObject Data)> NextFrame(WebSocket socket)
    {
        var buffer = new byte[64 * 1024];
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        var (op, data, _) = MatgateScreen.Decode(buffer.AsMemory(0, result.Count).ToArray());
        return (op, data);
    }

    private static async Task Until(Func<bool> isSo)
    {
        for (var wait = 0; wait < 250 && !isSo(); wait++)
        {
            await Task.Delay(20);
        }

        Assert.True(isSo());
    }

    /// <summary>The next WebSocket to Matgate goes to the test instead.</summary>
    private sealed class SocketPair : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<WebSocket> _far = new();

        public SocketPair()
        {
            _listener.Start();
            MatgateRelay.ConnectForTests = async (uri, _, cancellationToken) =>
            {
                Asked = uri;
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port, cancellationToken);
                var far = await _listener.AcceptTcpClientAsync(cancellationToken);
                _far.SetResult(WebSocket.CreateFromStream(far.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero));
                return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
            };
        }

        public Uri? Asked { get; private set; }

        /// <summary>Matgate's end.</summary>
        public Task<WebSocket> Far => _far.Task;

        public void Dispose() => _listener.Stop();
    }

    /// <summary>The release of the agent and the elevated setup, played by the test: nothing is loaded, asked or installed.</summary>
    private sealed class SetupStage : IDisposable
    {
        public SetupStage(TestData data)
        {
            Installed = Path.Combine(data.Folder, "installed", "matgate-agent");
            AgentPackage.HandlerForTests = () => new Release(Program); // one for every client, which disposes it
            ElevatedAgent.InstalledProgramForTests = () => Installed;
            ElevatedAgent.RunnerForTests = (program, arguments, _) => Task.FromResult(Run(program, arguments));
            AgentSetup.OnlineWait = TimeSpan.FromMilliseconds(50);
            AgentSetup.OnlinePoll = TimeSpan.FromMilliseconds(10);
        }

        public byte[] Program { get; } = "the agent"u8.ToArray();

        public string Installed { get; }

        public Func<string, IReadOnlyList<string>, int> Run { get; set; } = (_, _) => throw new InvalidOperationException("nothing to run");

        public void Install()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Installed)!);
            File.WriteAllText(Installed, "agent");
        }

        public void Dispose()
        {
            AgentSetup.OnlineWait = TimeSpan.FromSeconds(40);
            AgentSetup.OnlinePoll = TimeSpan.FromSeconds(1);
        }

        private sealed class Release(byte[] program) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                HttpContent content = request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal)
                    ? JsonContent.Create(new { version = "0.28.0.5", sha256 = Convert.ToHexString(SHA256.HashData(program)), size = program.Length })
                    : new ByteArrayContent(program);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }
        }
    }

    private sealed class Host : Matgate.Display.IScreenHost
    {
        public System.Collections.Concurrent.ConcurrentBag<string> Told { get; } = [];

        public void Dirty(int x, int y, int width, int height)
        {
        }

        public void Cursor(int hotX, int hotY, int width, int height, ReadOnlySpan<byte> rgba) => Told.Add("rgba");

        public void CursorHidden(bool hidden)
        {
        }

        public void CursorDefault()
        {
        }

        public void Event(string op, JsonObject data, ReadOnlyMemory<byte> payload = default) => Told.Add($"{op} {payload.Length}");

        public void Status(string state, string? message = null) => Told.Add(message ?? state);

        public Task<Matgate.Display.ScreenCredentials?> AskAsync(string[] need, string userName, string domain, bool failed, CancellationToken cancellationToken) =>
            Task.FromResult<Matgate.Display.ScreenCredentials?>(null);

        public void Audio(ReadOnlySpan<byte> pcm, int rate, int channels)
        {
        }

        public (int Width, int Height) WantedSize() => (0, 0);

        public void Log(string message)
        {
        }
    }
}

/// <summary>A multipart form as a server reads it.</summary>
internal static class MultipartForm
{
    public static async Task<Dictionary<string, (string? FileName, byte[] Bytes, string Text)>> ReadAsMultipartAsync(this HttpContent content, CancellationToken cancellationToken)
    {
        var parts = new Dictionary<string, (string?, byte[], string)>();
        foreach (var part in Assert.IsType<MultipartFormDataContent>(content))
        {
            var about = part.Headers.ContentDisposition!;
            var bytes = await part.ReadAsByteArrayAsync(cancellationToken);
            parts[about.Name!.Trim('"')] = (about.FileNameStar ?? about.FileName?.Trim('"'), bytes, Encoding.UTF8.GetString(bytes));
        }

        return parts;
    }
}
