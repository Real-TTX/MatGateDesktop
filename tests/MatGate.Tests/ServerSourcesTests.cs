using System.Net;
using System.Net.Http.Json;
using System.Text;
using Mat.Remote.Contracts.Desk;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Tests;

/// <summary>
/// The servers of the menu as one list (<see cref="ServerSources"/>): a MatGate server and a desk server of the same address are one entry, "Server hinzufügen"
/// finds out what an address is, the settings of earlier versions are completed, and the desk pages (waiting queue, own computers, invitations, a connection to a
/// Desk-ID) against fake servers.
/// </summary>
public sealed class ServerSourcesTests : IDisposable
{
    private const string Token = "mgd_sources-test";

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    /// <summary>Several servers by host: what each answers at /health and /app/api/desk/info, and the desk calls of a signed-in viewer.</summary>
    private sealed class FakeServers : HttpMessageHandler
    {
        public Dictionary<string, (string? Health, DeskInfo? Desk)> Hosts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<DeskSessionEntry> Sessions { get; } = [];

        public List<DeviceEntry> Devices { get; } = [];

        public DeskComputerList? Computers { get; set; }

        public List<InviteResponse> Invites { get; } = [];

        public List<string> Asked { get; } = [];

        public HttpStatusCode? Refuse { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Asked.Add($"{request.Method} {uri.AbsolutePath}");
            if (!Hosts.TryGetValue(uri.Host, out var host))
            {
                throw new HttpRequestException("no route to host");
            }

            switch (uri.AbsolutePath)
            {
                case "/health":
                    return host.Health is { } health ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(health, Encoding.UTF8, "application/json") } : new HttpResponseMessage(HttpStatusCode.NotFound);
                case DeskApi.InfoPath:
                    return host.Desk is { } info ? Json(info) : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (Refuse is { } status)
            {
                return new HttpResponseMessage(status);
            }

            if (request.Headers.Authorization?.Parameter != Token)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return (request.Method.Method, uri.AbsolutePath) switch
            {
                ("GET", DeskApi.SessionsPath) => Json(Sessions),
                ("GET", DeskApi.DevicesPath) => Json(Devices),
                ("GET", DeskComputerPaths.Computers) when Computers is not null => Json(Computers),
                ("GET", DeskApi.InvitesPath) => Json(Invites),
                ("POST", DeskApi.InvitesPath) => Json(await Create(request, cancellationToken)),
                ("DELETE", var path) when path.StartsWith(DeskApi.InvitesPath + "/", StringComparison.Ordinal) => Invites.RemoveAll(invite => invite.Code == path[(DeskApi.InvitesPath.Length + 1)..]) > 0
                    ? new HttpResponseMessage(HttpStatusCode.NoContent)
                    : new HttpResponseMessage(HttpStatusCode.NotFound),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private async Task<InviteResponse> Create(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var asked = await request.Content!.ReadFromJsonAsync<InviteRequest>(DeskApi.Json, cancellationToken);
            var invite = new InviteResponse("H3PQ", asked?.Note, AppClock.UtcNow.AddDays(7), new Dictionary<string, string> { ["windows"] = "/desk/quick/H3PQ/windows" }) { Created = AppClock.UtcNow };
            Invites.Insert(0, invite);
            return invite;
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: DeskApi.Json) };
    }

    private static readonly string MatgateHealth = """{"status":"ok","app":"matgate","version":"0.84.0"}""";

    private static DeskInfo Info(string kind, string name, params string[] more) => new(1, kind, name, "0.84.0", true, [.. DeskApi.Features, .. more]);

    private static FakeServers Install()
    {
        var servers = new FakeServers();
        MatgateService.HandlerForTests = () => servers;
        DeskServers.HandlerForTests = () => servers;
        return servers;
    }

    /// <summary>The desk part of a source as signed in (the browser sign-in itself is DeskTests').</summary>
    private static void SignInDesk(Guid deskAccountId) =>
        SettingsService.UpdateDeskAccounts(list => [.. list.Select(account => account.Id == deskAccountId
            ? account with { DeviceId = Guid.NewGuid(), UserName = "anna", DisplayName = "Anna Schmidt", ProtectedToken = TokenStore.Save(deskAccountId.ToString("D"), Token, SecretKind.Desk) }
            : account)]);

    [Fact]
    public void A_MatGate_server_and_a_desk_server_of_the_same_address_are_one_entry()
    {
        var matgate = MatgateService.Save(new MatgateAccount { Name = "MatGate Büro", ServerUrl = "https://gate.test" });
        SettingsService.UpdateDeskAccounts(list =>
        [
            new DeskAccount { Name = "Desk von gate", ServerUrl = "https://GATE.test/", Kind = DeskApi.KindMatgate },
            new DeskAccount { Name = "Support", ServerUrl = "https://desk.test", Kind = DeskApi.KindMatDesk },
        ]);

        var all = ServerSources.All();
        Assert.Equal(["MatGate Büro", "Support"], all.Select(source => source.Name));
        var gate = all[0];
        Assert.Equal((matgate.Id, ServerSourceKind.Matgate), (gate.Id, gate.Kind));
        Assert.NotNull(gate.Desk);
        Assert.Equal(ServerSourceKind.Desk, all[1].Kind);
        Assert.Null(all[1].Matgate);

        // Found by its own id and by the id of either part.
        Assert.Same(gate.Matgate, ServerSources.Find(gate.Desk!.Id)!.Matgate);
        Assert.Equal("Support", ServerSources.FindByAddress("https://desk.test/")!.Name);

        // Nothing signed in: not signed in; only the desk part: partly.
        Assert.False(gate.IsSignedIn);
        SignInDesk(gate.Desk.Id);
        gate = ServerSources.Find(gate.Id)!;
        Assert.True(gate.IsPartlySignedIn);
        Assert.False(gate.IsSignedIn);
        Assert.True(gate.HasDesk);
        Assert.False(gate.HasLibrary);
    }

    [Fact]
    public async Task Adding_a_server_finds_out_by_itself_what_it_is()
    {
        var servers = Install();
        servers.Hosts["gate.test"] = (MatgateHealth, Info(DeskApi.KindMatgate, "MatGate Labor"));
        servers.Hosts["desk.test"] = ("""{"status":"ok"}""", Info(DeskApi.KindMatDesk, "MatDesk Support"));
        servers.Hosts["old.test"] = (MatgateHealth, null);
        servers.Hosts["web.test"] = (null, null);

        // A MatGate server: gateway AND desk server, one entry, the name the server gives itself.
        var gate = await ServerSources.AddAsync("", "gate.test");
        Assert.Equal(("MatGate Labor", "https://gate.test", ServerSourceKind.Matgate), (gate.Name, gate.ServerUrl, gate.Kind));
        Assert.NotNull(gate.Matgate);
        Assert.Equal((DeskApi.KindMatgate, "MatGate Labor"), (gate.Desk!.Kind, gate.Desk.Name));
        Assert.Equal("0.84.0", gate.Matgate!.LastVersion);

        // A MatDesk: only the desk part, although its /health answers too.
        var desk = await ServerSources.AddAsync("Kunden-Support", "https://desk.test/");
        Assert.Equal(("Kunden-Support", ServerSourceKind.Desk), (desk.Name, desk.Kind));
        Assert.Null(desk.Matgate);

        // A MatGate server before Desk (0.66): only the gateway.
        var old = await ServerSources.AddAsync("Alt", "old.test");
        Assert.Null(old.Desk);
        Assert.Equal(ServerSourceKind.Matgate, old.Kind);

        // Neither, nobody, twice: refused at the address.
        var neither = await Assert.ThrowsAsync<BusinessException>(() => ServerSources.AddAsync("", "web.test"));
        Assert.Equal((nameof(ServerSource.ServerUrl), "Unter https://web.test antwortet weder ein MatGate-Server noch ein MatDesk."), (neither.Field, neither.Message));
        var nobody = await Assert.ThrowsAsync<BusinessException>(() => ServerSources.AddAsync("", "nobody.test"));
        Assert.Equal("Der Server ist unter https://nobody.test nicht erreichbar.", nobody.Message);
        var twice = await Assert.ThrowsAsync<BusinessException>(() => ServerSources.AddAsync("", "https://GATE.test"));
        Assert.Equal("Dieser Server ist schon eingerichtet.", twice.Message);
        Assert.Equal(3, ServerSources.All().Count);
        Assert.Equal(2, MatgateService.Accounts().Count);
        Assert.Equal(2, DeskServers.Accounts().Count);

        // The policy turns it off; a locked configuration adds nothing.
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        await Assert.ThrowsAsync<BusinessException>(() => ServerSources.AddAsync("", "web.test"));
        AccessPolicy.UsePolicyReaderForTests(_ => false);

        // Renamed: both parts; removed: both parts.
        var renamed = await ServerSources.SaveAsync(gate.Id, "Labor", gate.ServerUrl);
        Assert.Equal(("Labor", "Labor"), (renamed.Matgate!.Name, renamed.Desk!.Name));
        await ServerSources.DeleteAsync(gate.Id);
        Assert.Equal(["Alt", "Kunden-Support"], ServerSources.All().Select(source => source.Name));
        Assert.Single(DeskServers.Accounts());
    }

    [Fact]
    public async Task The_part_a_server_of_an_earlier_version_was_missing_is_added_at_the_start()
    {
        var servers = Install();
        servers.Hosts["gate.test"] = (MatgateHealth, Info(DeskApi.KindMatgate, "MatGate Labor"));
        servers.Hosts["desk-of-gate.test"] = (MatgateHealth, Info(DeskApi.KindMatgate, "MatGate Zwei"));
        servers.Hosts["desk.test"] = ("""{"status":"ok"}""", Info(DeskApi.KindMatDesk, "MatDesk"));
        var gate = MatgateService.Save(new MatgateAccount { Name = "Gateway", ServerUrl = "https://gate.test" });
        SettingsService.UpdateDeskAccounts(_ =>
        [
            new DeskAccount { Name = "Zwei", ServerUrl = "https://desk-of-gate.test", Kind = DeskApi.KindMatgate },
            new DeskAccount { Name = "Support", ServerUrl = "https://desk.test", Kind = DeskApi.KindMatDesk },
        ]);

        await ServerSources.CompleteAsync();

        var all = ServerSources.All();
        Assert.Equal(["Gateway", "Support", "Zwei"], all.Select(source => source.Name));
        Assert.All(all.Where(source => source.Kind == ServerSourceKind.Matgate), source => Assert.True(source.Matgate is not null && source.Desk is not null));
        Assert.Equal(gate.Id, all[0].Id);
        Assert.Null(all[1].Matgate); // a MatDesk stays a desk server
        Assert.False(all[0].Desk!.IsSignedIn); // added, not signed in: the entry offers "Anmelden"

        // Asked once more, nothing more is added.
        await ServerSources.CompleteAsync();
        Assert.Equal(3, DeskServers.Accounts().Count);
        Assert.Equal(2, MatgateService.Accounts().Count);
    }

    [Fact]
    public async Task The_waiting_queue_lists_the_hosts_that_wait_and_a_401_signs_out_here()
    {
        var servers = Install();
        servers.Hosts["desk.test"] = (null, Info(DeskApi.KindMatDesk, "MatDesk"));
        var source = await ServerSources.AddAsync("Support", "desk.test");
        await Assert.ThrowsAsync<BusinessException>(() => ServerSources.RefreshQueueAsync(source.Id)); // not signed in
        SignInDesk(source.Desk!.Id);
        var now = AppClock.UtcNow;
        servers.Sessions.AddRange(
        [
            new DeskSessionEntry("482915307", "Empfang", "Windows 11", "quick", now.AddMinutes(-2), null, false) { ViewMode = true },
            new DeskSessionEntry("615204873", "Lager", "Windows 10", "quick", now.AddMinutes(-9), "K7MP", false),
            new DeskSessionEntry("731640258", "Kasse", "Windows 11", "device", now.AddDays(-1), null, false),
        ]);
        var changed = 0;
        void Count(object? sender, EventArgs e) => changed++;
        ServerSources.Changed += Count;
        try
        {
            var queue = await ServerSources.RefreshQueueAsync(source.Id);

            // The devices are "Meine Computer", not the queue; the longest waiting first.
            Assert.Equal(["Lager", "Empfang"], queue.Entries.Select(entry => entry.Name));
            Assert.Same(queue, ServerSources.Queue(source.Id));
            Assert.True(changed > 0);

            // The tree shows the number at the server and at its queue.
            var tree = LibraryService.Tree("", new HashSet<Guid> { source.Id });
            Assert.Equal((2, true), (tree.Single(row => row.Source is not null).Count, tree.Single(row => row.Source is not null).HasQueueCount));
            Assert.Equal(
                [DeskView.NewConnection, DeskView.Queue, DeskView.Computers, DeskView.Invites],
                tree.Where(row => row.DeskView is not null).Select(row => row.DeskView!.Value));
            Assert.Equal(2, tree.Single(row => row.DeskView == DeskView.Queue).Count);
            Assert.Equal(TreeSection.DeskServers, tree.First(row => row.Section is not null && row.Section != TreeSection.ThisComputer).Section);

            // Signed out over there: the next read says so and this computer forgets the token.
            servers.Refuse = HttpStatusCode.Unauthorized;
            var gone = await Assert.ThrowsAsync<BusinessException>(() => ServerSources.RefreshQueueAsync(source.Id));
            Assert.Contains("nicht mehr angemeldet", gone.Message, StringComparison.Ordinal);
            Assert.False(ServerSources.Find(source.Id)!.HasDesk);
            Assert.Null(ServerSources.Queue(source.Id));
        }
        finally
        {
            ServerSources.Changed -= Count;
        }
    }

    [Fact]
    public async Task The_own_computers_are_the_devices_and_the_saved_computers_one_row_per_desk_id()
    {
        var servers = Install();
        servers.Hosts["desk.test"] = (null, Info(DeskApi.KindMatDesk, "MatDesk", DeskApi.FeatureComputers));
        var source = await ServerSources.AddAsync("Support", "desk.test");
        SignInDesk(source.Desk!.Id);
        var group = Guid.NewGuid();
        var profile = Guid.NewGuid();
        servers.Devices.AddRange(
        [
            new DeviceEntry("731640258", "Kasse", "Windows 11", true, DeviceAssignment.User, null),
            new DeviceEntry("220984613", "Keller", "Windows Server", false, DeviceAssignment.Group, "Technik"),
        ]);
        servers.Computers = new DeskComputerList(
            [
                new DeskSavedComputer(Guid.NewGuid(), "220984613", "Server Keller", Note: "Rack 2"),
                new DeskSavedComputer(Guid.NewGuid(), "558301947", "Praxis", GroupId: group, ProfileId: profile),
            ],
            [new DeskComputerGroup(group, "Kunden")],
            [new DeskProfile(profile, "Nur schauen", new DeskConnectionSettings { Mode = DeskModes.View })]);

        var computers = await ServerSources.ComputersAsync(source.Id);

        Assert.Equal(["Kasse", "Praxis", "Server Keller"], computers.Select(computer => computer.Name));
        var keller = computers.Single(computer => computer.DeskId == "220984613");
        Assert.Equal((true, true, false, "Technik", "Rack 2"), (keller.IsDevice, keller.IsSaved, keller.Online, keller.Group, keller.Note));
        var praxis = computers.Single(computer => computer.DeskId == "558301947");
        Assert.Equal((false, true, (bool?)null, "Kunden", DeskModes.View), (praxis.IsDevice, praxis.IsSaved, praxis.Online, praxis.Group, praxis.Mode));

        // A server without the feature "computers" is not asked for them.
        servers.Asked.Clear();
        SettingsService.UpdateDeskAccounts(list => [.. list.Select(account => account with { Features = [DeskApi.FeatureScreen, DeskApi.FeatureViewMode] })]);
        Assert.Equal(2, (await ServerSources.ComputersAsync(source.Id)).Count);
        Assert.DoesNotContain($"GET {DeskComputerPaths.Computers}", servers.Asked);
    }

    [Fact]
    public async Task Invitations_are_made_listed_and_taken_back_where_the_server_can()
    {
        var servers = Install();
        servers.Hosts["desk.test"] = (null, Info(DeskApi.KindMatDesk, "MatDesk", DeskApi.FeatureInvites));
        var source = await ServerSources.AddAsync("Support", "desk.test");
        SignInDesk(source.Desk!.Id);

        var invite = await ServerSources.CreateInviteAsync(source.Id, "  Frau Müller  ");
        Assert.Equal(("H3PQ", "Frau Müller"), (invite.Code, invite.Note));
        Assert.Equal(["H3PQ"], (await ServerSources.InvitesAsync(source.Id)).Select(item => item.Code));
        Assert.Equal("https://desk.test/desk/quick/H3PQ/windows", ServerSources.DownloadAddress(source.Id, invite.Downloads["windows"]));
        await Assert.ThrowsAsync<BusinessException>(() => ServerSources.CreateInviteAsync(source.Id, new string('x', 201)));

        await ServerSources.DeleteInviteAsync(source.Id, "H3PQ");
        Assert.Empty(await ServerSources.InvitesAsync(source.Id));
        await Assert.ThrowsAsync<BusinessException>(() => ServerSources.DeleteInviteAsync(source.Id, "H3PQ")); // 404

        // An older server lists none and takes none back: the ones made here are shown, not asked for.
        SettingsService.UpdateDeskAccounts(list => [.. list.Select(account => account with { Features = [DeskApi.FeatureScreen, DeskApi.FeatureViewMode] })]);
        source = ServerSources.Find(source.Id)!;
        Assert.False(ServerSources.CanListInvites(source));
        servers.Asked.Clear();
        await ServerSources.CreateInviteAsync(source.Id, null);
        Assert.Equal(["H3PQ"], (await ServerSources.InvitesAsync(source.Id)).Select(item => item.Code));
        Assert.DoesNotContain($"GET {DeskApi.InvitesPath}", servers.Asked);
        await Assert.ThrowsAsync<BusinessException>(() => ServerSources.DeleteInviteAsync(source.Id, "H3PQ"));
    }

    [Fact]
    public async Task A_desk_id_becomes_a_connection_that_opens_unsaved_or_goes_into_the_library()
    {
        var servers = Install();
        servers.Hosts["desk.test"] = (null, Info(DeskApi.KindMatDesk, "MatDesk"));
        servers.Hosts["old.test"] = (null, new DeskInfo(1, DeskApi.KindMatDesk, "Alt", "0.1.0", true, [DeskApi.FeatureScreen]));
        var source = await ServerSources.AddAsync("Support", "desk.test");
        var old = await ServerSources.AddAsync("Alt", "old.test");
        Assert.Throws<BusinessException>(() => ServerSources.ConnectionFor(source.Id, "482915307")); // not signed in
        SignInDesk(source.Desk!.Id);
        SignInDesk(old.Desk!.Id);

        var connection = ServerSources.ConnectionFor(source.Id, "482 915 307", "Empfang", viewOnly: true);
        Assert.Equal(("482915307", "Empfang", ConnectionProtocol.Desk, true, "https://desk.test"), (connection.Host, connection.Name, connection.Protocol, connection.DeskViewOnly, connection.DeskServerUrl));
        Assert.Equal(source.Desk.Id, connection.DeskAccountId);
        Assert.Equal(connection.Id, ServerSources.ConnectionFor(source.Id, "482-915-307").Id); // the same computer: the same session
        Assert.Equal("482 915 307", ServerSources.ConnectionFor(source.Id, "482915307").Name);
        Assert.Null(LibraryService.FindConnection(connection.Id));

        var wrong = Assert.Throws<BusinessException>(() => ServerSources.ConnectionFor(source.Id, "12 34"));
        Assert.Equal("DeskId", wrong.Field);
        Assert.Equal("Mode", Assert.Throws<BusinessException>(() => ServerSources.ConnectionFor(old.Id, "482915307", viewOnly: true)).Field);

        var saved = ServerSources.SaveToLibrary(source.Id, "482915307", "Empfang", viewOnly: false);
        Assert.Equal(saved.Id, ServerSources.Saved(source.Id, "482915307")!.Id);
        Assert.NotEqual(connection.Id, saved.Id);
        Assert.Null(ServerSources.Saved(old.Id, "482915307"));
    }
}
