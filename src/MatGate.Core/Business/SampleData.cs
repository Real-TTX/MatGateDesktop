using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>
/// The sample library of the snapshots and UI tests: folders (Büro, Kunden › Müller GmbH, Labor), saved credentials, RDP, VNC and SSH
/// connections, a file share, a website and a database, with favourites and "last used", a Matgate account. Only ever written into a data folder of its own (snapshot, tests).
/// </summary>
public static class SampleData
{
    public static readonly Guid OfficeFolderId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000001");
    public static readonly Guid CustomersFolderId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000002");
    public static readonly Guid MuellerFolderId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000003");
    public static readonly Guid LabFolderId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000004");
    public static readonly Guid AdminCredentialId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000011");
    public static readonly Guid RootCredentialId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000012");
    public static readonly Guid TerminalServerId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000021");
    public static readonly Guid FileServerId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000022");
    public static readonly Guid MuellerErpId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000023");
    public static readonly Guid MuellerWebId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000024");
    public static readonly Guid RaspberryId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000025");
    public static readonly Guid BuildAgentId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000026");
    public static readonly Guid OfficeShareId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000027");
    public static readonly Guid IntranetId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000028");
    public static readonly Guid MuellerDatabaseId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000029");
    public static readonly Guid MatgateAccountId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000031");
    public static readonly Guid MatgateDeviceId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000032");
    public static readonly Guid MatgateErpId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000041");
    public static readonly Guid MatgateSqlId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000042");
    public static readonly Guid MatgateGitId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000043");
    public static readonly Guid MatgateWatchId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000044");
    public static readonly Guid MatgateAgentId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000045");
    public static readonly Guid DeskAccountId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000051");
    public static readonly Guid DeskDeviceId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000052");
    public static readonly Guid KasseHamburgId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000053");
    public static readonly Guid MatgateDeskAccountId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000054");
    public static readonly Guid MatgateDeskDeviceId = Guid.Parse("6f1c2a10-0000-4000-8000-000000000055");

    /// <summary>Writes the sample library (the data folder must be a fresh one).</summary>
    public static void Create()
    {
        var now = AppClock.UtcNow;
        MatgateService.Save(new MatgateAccount { Id = MatgateAccountId, Name = "MatGate Büro", ServerUrl = "https://matgate.example.com", UserName = "anna" });
        SettingsService.UpdateMatgateAccounts(list => [.. list.Select(account => account with
        {
            LastChecked = now.AddHours(-2), LastVersion = "0.103.0", DeviceId = MatgateDeviceId, DisplayName = "Anna Schmidt", LibraryFetched = now.AddMinutes(-4),
        })]);
        MatgateStore.Write(MatgateAccountId, new MatgateLibrary
        {
            Revision = "sample",
            User = new MatgateLibraryUser { UserName = "anna", DisplayName = "Anna Schmidt", CanCreatePrivate = true },
            Folders = [new() { Path = "Kunden", Name = "Kunden" }, new() { Path = "Kunden/Müller GmbH", Name = "Müller GmbH", Parent = "Kunden" }, new() { Path = "Rechenzentrum", Name = "Rechenzentrum" }],
            Connections =
            [
                new() { Id = MatgateErpId, Name = "ERP Müller", Protocol = "rdp", Host = "erp.mueller-gmbh.de", Port = 3390, UserName = "support", Domain = "MUELLER", Folder = "Kunden/Müller GmbH", Level = "Connect", KeyboardLayout = "de-de-qwertz", HasStoredLogin = true, CredentialName = "Support Müller" },
                new() { Id = MatgateSqlId, Name = "SQL-Server", Protocol = "rdp", Host = "sql01.rz.local", Port = 3389, UserName = "administrator", HasStoredLogin = true, HasPassword = true, Folder = "Rechenzentrum", Level = "Manage", KeyboardLayout = "de-de-qwertz", IsPrivate = true, CanDelete = true },
                new() { Id = MatgateWatchId, Name = "Leitstand", Protocol = "vnc", Host = "leitstand.rz.local", Port = 5900, Folder = "Rechenzentrum", Level = "ReadOnly", HasStoredLogin = true },
                new() { Id = MatgateGitId, Name = "Git", Protocol = "ssh", Host = "git.rz.local", Port = 22, UserName = "git", Folder = "Rechenzentrum", Level = "Edit", HasStoredLogin = true, HasPrivateKey = true },
            ],
        });

        LibraryService.SaveFolder(new RemoteFolder { Id = OfficeFolderId, Name = "Büro" });
        LibraryService.SaveFolder(new RemoteFolder { Id = CustomersFolderId, Name = "Kunden" });
        LibraryService.SaveFolder(new RemoteFolder { Id = MuellerFolderId, Name = "Müller GmbH", ParentId = CustomersFolderId });
        LibraryService.SaveFolder(new RemoteFolder { Id = LabFolderId, Name = "Labor" });

        CredentialService.Save(new StoredCredential { Id = AdminCredentialId, Name = "Domänen-Admin Büro", UserName = "admin", Domain = "BUERO" }, "sample-password");
        CredentialService.Save(new StoredCredential { Id = RootCredentialId, Name = "root Labor", UserName = "root" }, newPassword: null);

        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = TerminalServerId, Name = "Terminalserver", Protocol = ConnectionProtocol.Rdp, Host = "ts01.buero.local", FolderId = OfficeFolderId,
            CredentialId = AdminCredentialId, IsFavorite = true, Notes = "Für alle im Büro – Office und DATEV.", Tags = "Büro, Windows",
        });
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = FileServerId, Name = "Dateiserver", Protocol = ConnectionProtocol.Rdp, Host = "fs01.buero.local", FolderId = OfficeFolderId,
            CredentialId = AdminCredentialId, Quality = SessionQuality.Medium,
        });
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = MuellerErpId, Name = "ERP Müller", Protocol = ConnectionProtocol.Rdp, Host = "erp.mueller-gmbh.de", Port = 3390, FolderId = MuellerFolderId,
            UserName = "support", Domain = "MUELLER", Via = ConnectVia.Matgate, MatgateAccountId = MatgateAccountId, MatgateConnectionId = MatgateErpId, SessionOnMatgate = true,
            Tags = "Kunde",
        });
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = MuellerWebId, Name = "Webserver Müller", Protocol = ConnectionProtocol.Ssh, Host = "web.mueller-gmbh.de", FolderId = MuellerFolderId,
            UserName = "deploy", IsFavorite = true, Tags = "Kunde, Linux",
        });
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = RaspberryId, Name = "Raspberry Pi Werkstatt", Protocol = ConnectionProtocol.Vnc, Host = "192.168.20.41", FolderId = LabFolderId,
            Notes = "Anzeige der Maschinenlaufzeiten.",
        });
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = BuildAgentId, Name = "Build-Agent", Protocol = ConnectionProtocol.Ssh, Host = "build01.lab.local", Port = 2222, FolderId = LabFolderId,
            CredentialId = RootCredentialId,
        });

        // "last used" as if the week had been a normal one
        LibraryStore.Update(library =>
        {
            for (var index = 0; index < library.Connections.Count; index++)
            {
                var connection = library.Connections[index];
                DateTimeOffset? used = connection.Id == TerminalServerId ? now.AddMinutes(-20)
                    : connection.Id == MuellerWebId ? now.AddHours(-3)
                    : connection.Id == RaspberryId ? now.AddDays(-2)
                    : connection.Id == FileServerId ? now.AddDays(-5)
                    : null;
                library.Connections[index] = connection with { LastUsed = used };
            }
        });
        LibraryService.Raise(syncToo: false);
    }

    /// <summary>
    /// The desk side besides (the snapshots; the tests count the connections of <see cref="Create"/>): a MatDesk "Support Büro" (signed in), the desk part of the
    /// MatGate server of <see cref="Create"/> (signed in - one server in the menu with both), and a Desk connection "Kasse Hamburg". <see cref="DeskServer"/> answers
    /// for both servers (the tokens are the sample ones, in the test store of the tokens).
    /// </summary>
    public static void CreateDesk()
    {
        var now = AppClock.UtcNow;
        var features = (IReadOnlyList<string>)[.. Mat.Remote.Contracts.Desk.DeskApi.Features, Mat.Remote.Contracts.Desk.DeskApi.FeatureUnattended, Mat.Remote.Contracts.Desk.DeskApi.FeatureComputers, Mat.Remote.Contracts.Desk.DeskApi.FeatureInvites];
        SettingsService.UpdateDeskAccounts(list =>
        [
            .. list,
            new DeskAccount
            {
                Id = DeskAccountId, Name = "Support Büro", ServerUrl = "https://desk.example.com", Kind = "matdesk", Version = "0.10.0", Features = features, LastChecked = now.AddHours(-1),
                UserName = "anna", DisplayName = "Anna Schmidt", DeviceId = DeskDeviceId,
                ProtectedToken = TokenStore.Save(DeskAccountId.ToString("D"), DeskServer.Token, SecretKind.Desk),
            },
            new DeskAccount
            {
                Id = MatgateDeskAccountId, Name = "MatGate Büro", ServerUrl = "https://matgate.example.com", Kind = "matgate", Version = "0.103.0", Features = Mat.Remote.Contracts.Desk.DeskApi.Features, LastChecked = now.AddHours(-2),
                UserName = "anna", DisplayName = "Anna Schmidt", DeviceId = MatgateDeskDeviceId,
                ProtectedToken = TokenStore.Save(MatgateDeskAccountId.ToString("D"), DeskServer.Token, SecretKind.Desk),
            },
        ]);
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = KasseHamburgId, Name = "Kasse Hamburg", Protocol = ConnectionProtocol.Desk, Host = "731640258", DeskAccountId = DeskAccountId, FolderId = MuellerFolderId,
            Notes = "Fernwartung: die Person an der Kasse wird gefragt.", Tags = "Kunde",
        });
    }

    /// <summary>
    /// The desk servers of <see cref="CreateDesk"/> as far as the menu asks them (<c>DeskServers.HandlerForTests</c> of the snapshots and UI tests): the waiting queue,
    /// the own computers, the invitations. Nothing goes out.
    /// </summary>
    public sealed class DeskServer : HttpMessageHandler
    {
        public const string Token = "mgd_sample";

        private static readonly Dictionary<string, string> Downloads = new() { ["windows"] = "/desk/quick/K7MP/windows", ["macos"] = "/desk/quick/K7MP/macos" };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var now = AppClock.UtcNow;
            var path = request.RequestUri!.AbsolutePath;
            var isMatDesk = request.RequestUri.Host == "desk.example.com";
            if (request.Headers.Authorization?.Parameter != Token)
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            }

            object? answer = (request.Method.Method, path) switch
            {
                ("GET", Mat.Remote.Contracts.Desk.DeskApi.SessionsPath) => isMatDesk
                    ? new List<Mat.Remote.Contracts.Desk.DeskSessionEntry>
                    {
                        new("482915307", "Empfang-PC", "Windows 11", "quick", now.AddMinutes(-6), "K7MP", false) { ViewMode = true },
                        new("615204873", "MacBook Lena", "macOS 15", "quick", now.AddMinutes(-2), null, false) { ViewMode = true },
                        new("307558190", "Lager", "Windows 10", "quick", now.AddMinutes(-14), null, true) { ActiveMode = "control", TakenBy = "Tom Berger" },
                        new("731640258", "Kasse Hamburg", "Windows 11", "device", now.AddDays(-3), null, false) { ViewMode = true },
                    }
                    : [new("904117362", "Buchhaltung 2", "Windows 11", "quick", now.AddMinutes(-1), null, false) { ViewMode = true }],
                ("GET", Mat.Remote.Contracts.Desk.DeskApi.DevicesPath) => new List<Mat.Remote.Contracts.Desk.DeviceEntry>
                {
                    new("731640258", "Kasse Hamburg", "Windows 11", true, "user", null) { LastSeen = now },
                    new("220984613", "Server Keller", "Windows Server 2022", false, "group", "Technik") { LastSeen = now.AddDays(-2) },
                },
                ("GET", Mat.Remote.Contracts.Desk.DeskComputerPaths.Computers) => new Mat.Remote.Contracts.Desk.DeskComputerList(
                    [new(Guid.Parse("6f1c2a10-0000-4000-8000-000000000061"), "558301947", "Praxis Dr. Weber", Note: "Empfang")],
                    [],
                    []),
                ("GET", Mat.Remote.Contracts.Desk.DeskApi.InvitesPath) => new List<Mat.Remote.Contracts.Desk.InviteResponse>
                {
                    new("K7MP", "Frau Müller, Drucker", now.AddDays(6), Downloads) { Created = now.AddDays(-1) },
                    new("Q4TZ", null, now.AddDays(2), Downloads) { Created = now.AddDays(-5) },
                },
                ("POST", Mat.Remote.Contracts.Desk.DeskApi.InvitesPath) => new Mat.Remote.Contracts.Desk.InviteResponse("R9XC", null, now.AddDays(7), Downloads) { Created = now },
                _ => null,
            };
            if (request.Method == HttpMethod.Delete && path.StartsWith(Mat.Remote.Contracts.Desk.DeskApi.InvitesPath + "/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));
            }

            return Task.FromResult(answer is null
                ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(answer, answer.GetType(), options: Mat.Remote.Contracts.Desk.DeskApi.Json) });
        }
    }

    /// <summary>An agent on the MatGate server besides, which knows them from 0.107 on (the snapshots; the tests count the connections of <see cref="Create"/>).</summary>
    public static void CreateAgent()
    {
        var library = MatgateService.Library(MatgateAccountId)!;
        MatgateStore.Write(MatgateAccountId, library with
        {
            Connections =
            [
                .. library.Connections,
                new() { Id = MatgateAgentId, Name = "Werkstatt-PC", Protocol = "agent", Folder = "Rechenzentrum", Level = "Manage", HasStoredLogin = true, HasPassword = true, IsPrivate = true, CanDelete = true },
            ],
        });
        SettingsService.UpdateMatgateAccounts(list => [.. list.Select(account => account.Id == MatgateAccountId ? account with { LastVersion = "0.107.0", Features = ["agent"] } : account)]);
    }

    /// <summary>A file share, a website and a database besides (the snapshots; the tests count the connections of <see cref="Create"/>).</summary>
    public static void CreateFilesWebDatabase()
    {
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = OfficeShareId, Name = "Ablage Büro", Protocol = ConnectionProtocol.Smb, Host = "fs01.buero.local", RootPath = "daten", FolderId = OfficeFolderId,
            CredentialId = AdminCredentialId, Tags = "Büro, Dateien",
        });
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = IntranetId, Name = "Intranet", Protocol = ConnectionProtocol.Web, Url = "https://intranet.buero.local", FolderId = OfficeFolderId,
        });
        LibraryService.SaveConnection(new RemoteConnection
        {
            Id = MuellerDatabaseId, Name = "Datenbank Müller", Protocol = ConnectionProtocol.MsSql, Host = "sql.mueller-gmbh.de", Database = "erp", FolderId = MuellerFolderId,
            UserName = "report", IgnoreCertificate = true, Tags = "Kunde",
        });
    }
}
