# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What MatGate is

A **remote manager** for **Windows, macOS and Linux** (like Royal TS / mRemoteNG, in the line of the Thix apps): folders, connections (RDP,
VNC, SSH; files over SFTP, FTP, SMB, WebDAV; websites; databases SQL Server, MySQL, PostgreSQL) and saved credentials in one library;
every connection opens as a tab of MatGate's main window (or a window of its own; SSH optionally in the system's terminal): Remote
Desktop and VNC with Matgate's engine, SSH in MatGate's own terminal, files and databases with Matgate's clients (Mat.Remote/Files,
Mat.Remote/Database), websites in the system's browser engine (WebView2 on Windows, WKWebView on macOS). **Matgate first:** the remote engine is Matgate's own (`Mat.Remote`, submodule `external/Matgate`), so a connection
means the same in both and an engine fix lands once. MatGate is the **on-premise** alternative: it needs no Matgate. Optional:
**MatCloud** (sibling repository `../MatCloud`, app id `gate`, general sync) keeps folders, connections and credentials –
never a password – the same on every device; **Matgate** accounts (app API of Matgate 0.58+: sign-in in the browser, its library, connecting through its relay or as a session on Matgate, writing connections back; see
`docs/matgate-plan.md` in Matgate); **Desk servers** (Matgate 0.66+, MatDesk - everything that speaks the Desk-API v1, found by `/app/api/desk/info`) for the connection type **Desk** (Desk-ID @ account: a computer that shares its screen with a supporter - QuickDesk, MatDesk "share this PC", an agent in desk mode - shown in the same viewer as a remote desktop, with the handshake of the Desk-API: password, question at the other computer; Matgate's `docs/matdesk-plan.md`, step 9.4; modes "Steuern" / "Nur ansehen" with "Steuerung anfordern", step 10); **MatGate agents** (Matgate 0.107+, the feature `agent` of `/app/api/me`; Matgate's `docs/thixgate-plan.md`, Stufe 6): connections of the type Agent in the library of a server open as screen, files or terminal, and "Agent installieren" sets one up on this computer. UI in **German and English** (MatDesign docs/LANGUAGES.md): the system decides, the setting Sprache/Language (Einstellungen › Allgemein) overrides it at the next start; code, comments and identifiers English.
The sign-in at MatCloud starts with `https://matcloud.info` (`CloudSyncService.DefaultServerUrl`) while no cloud was used yet; the address used before stays, also after signing out.

Stack: **.NET 10**, C#, **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign, a COPY in `src/MatGate/MatDesktop/`),
xUnit (+ Avalonia.Headless). The scaffolding (setup, updates, autostart, tray, self test, snapshots, CI) comes from ThixSync / ThixTunnel;
the app follows MatDesign's rules DESK, TRAY, SETUP.

Tray-Standard (entschieden 13.12.2026): "Anwendung ins Tray minimieren" off and the autostart off for a new installation (an ordinary
program); closing the main window then ends MatGate – with connected sessions and "Vor dem Schließen fragen" on it asks once first, as
"Trennen" does. "Beenden" in the tray stays as it was. A settings.json without the value keeps the default (no migration).

## Build / run / test

- Clone with the engine: `git clone --recurse-submodules …` (or `git submodule update --init`).
- `dotnet build MatGate.slnx` – expected: 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`,
  elsewhere `net10.0` (`DesktopTargetFramework`); `Mat.Remote` stays `net10.0`.
- `dotnet test MatGate.slnx`:
  - `tests/MatGate.Tests` (no UI): library with every check and policy, vault, import/export (.thixgate.json, .rdp), engine targets,
    SSH arguments, the sync of two computers against `FakeCloud`, Matgate (`MatgateTests`: sign-in with PKCE against a fake, library + ETag, take-over, relay, writing back, the session on Matgate over a WebSocket pair), setup/autostart/updates (`PlatformTests`).
  - `tests/MatGate.UiTests`: the UI headless (every page light/dark, the forms, toolbar, tray, snapshot, key map, the clipboard of a session against a stand-in engine (UiTests.Clipboard: a copy without a focus change, sent again after "clipfailed", text before a picture, Cmd as Ctrl, the terminal, the website tab's Edit keys), the copies of MatDesktop
    and of MatCloud's contract unchanged, no window writes a colour of its own (but KindSign); `MATGATE_SCREENSHOTS=<folder>` keeps screenshots).
  - `SessionEndToEndTests` (opt-in): real sessions against Matgate's test desktop (`external/Matgate/tests/desktop`: xrdp 3389, FreeRDP
    shadow with NLA 3390, TigerVNC 5901). `docker build -t matgate-e2e-desktop external/Matgate/tests/desktop`,
    `docker run -d -p 13389:3389 -p 13390:3390 -p 15901:5901 matgate-e2e-desktop`, then `MATGATE_E2E_DESKTOP=127.0.0.1`,
    `MATGATE_E2E_PORTS=13389,13390,15901`. `SessionLocalEndToEndTests` types into the xterm of the session (US layout): the clipboard
    both ways (xclip), the status, the full-screen bar; the drive only with `MATGATE_E2E_DRIVE=1` (xrdp must mount it with FUSE: run
    the container with `--device /dev/fuse --cap-add SYS_ADMIN`; in Docker Desktop xrdp sees the drive but does not mount it).
  - SSH (opt-in, `TerminalTests` and `SessionEndToEndTests`): `docker run -d -p 12222:2222 -e USER_NAME=demo -e USER_PASSWORD=demo-only-pw
    -e PASSWORD_ACCESS=true lscr.io/linuxserver/openssh-server` (Matgate's test SSH server), then `MATGATE_E2E_SSH=127.0.0.1:12222`.
  - Files and databases (opt-in, `FilesDatabasesWebTests` and `UiTests.Panels`): `MATGATE_E2E_FILES=1`, `MATGATE_E2E_DB=1` against
    test-only containers: SFTP = the SSH container above, `docker run -d -p 1445:445 dperson/samba -u "demo;demo-only-pw" -s "daten;/share;yes;no;no;demo" -p`,
    `docker run -d -p 12121:21 -p 21000-21010:21000-21010 -e USERS="demo|demo-only-pw" -e ADDRESS=127.0.0.1 delfer/alpine-ftp-server`,
    `docker run -d -p 18080:80 -e AUTH_TYPE=Basic -e USERNAME=demo -e PASSWORD=demo-only-pw bytemark/webdav`,
    `docker run -d -p 15432:5432 -e POSTGRES_USER=demo -e POSTGRES_PASSWORD=demo-only-pw -e POSTGRES_DB=shop postgres:16-alpine`,
    `docker run -d -p 13306:3306 -e MYSQL_ROOT_PASSWORD=demo-only-pw -e MYSQL_DATABASE=shop -e MYSQL_USER=demo -e MYSQL_PASSWORD=demo-only-pw mysql:8.4`,
    `docker run -d -p 11433:1433 -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='Demo-only-pw1!' mcr.microsoft.com/mssql/server:2022-latest`.
    The website tab is tested with a stand-in browser (headless has no native view); the self test opens a real WebView2.
  - `MatgateEndToEndTests` (opt-in): MatGate against a real Matgate – sign-in through its pages, library, writing back, RDP/VNC sessions through its
    relay and as sessions on Matgate into the test desktop. `MATGATE_E2E_MATGATE=<address>`, `MATGATE_E2E_MATGATE_USER`, `MATGATE_E2E_MATGATE_PASSWORD` (a test
    Matgate whose connections lead to the test desktop above, with the test passwords stored in Matgate, and whose user may create connections;
    `dotnet run --project external/Matgate/Matgate` with `MATGATE_DATA_DIR`,
    `MATGATE_ADMIN_USER/_PASSWORD`, `ASPNETCORE_URLS=http://127.0.0.1:18200` does).
    `MATGATE_E2E_AGENT=<matgate-agent program>` besides (`MatgateEndToEndTests.Agent`): the button "Agent installieren", then screen, files, terminal and "Agent entfernen" with that agent as an ordinary
    program in its test mode. `MATGATE_E2E_AGENT=install` really installs the agent of the release as a service: only on a throwaway computer. `.github/workflows/agent.yml` does both (Windows; macOS for
    pull requests, on GitHub's - never on the Mac mini).
  - `DeskEndToEndTests` (opt-in): the connection type Desk against a real Matgate and real agents in desk mode (`matgate-agent desk --server <address>` with
    `MATGATE_AGENT_SCREEN_TEST=1` and a console that answers y; a second one that answers n). `MATGATE_E2E_DESK`, `_DESK_USER`, `_DESK_PASSWORD`, `_HOST_ID`,
    `_HOST_PASSWORD`, optional `_DECLINE_ID`, `_DECLINE_PASSWORD`, `_SEND_INPUT=1` (only for a host in test mode). Matgate and agent are started natively (`dotnet`), no Docker.
  Tests never touch real data, the Keychain, the registry or LaunchAgents (`TestData`); a test's main window only hides where closing
  it would end MatGate (`TestWindows.HiddenOnExit`).
- **UI tests** (`[AvaloniaFact]`) run on the UI thread, so the app goes on only when the test lets it: through `Settle`, `WaitUntil` and `RunFor` of `UiLoop`
  (there in every file of the project), never through a pump of their own. `Dispatcher.RunJobs` looks at the timers only after a job it ran: in a window at
  rest no `DispatcherTimer` fired. `TestData` begins and ends every test: it waits until the app of the UI test before is gone, and closes the windows a test
  left (`UiTestApp`; `UiTestAppTests` holds both). Every step that runs tests has `timeout-minutes` and `--blame-hang-timeout` (`WorkflowTests`): a test that
  hangs is named and ends the job.
- **Snapshots:** `dotnet run --project src/MatGate -- --snapshot docs/images [--language en]` draws every window headless (light, dark, 1x) from
  `SampleData` (Core: folders Büro, Kunden › Müller GmbH, Labor; credentials; RDP/VNC/SSH connections; a Matgate; for the snapshots also
  `CreateFilesWebDatabase`: an SMB share, a website, a database; `CreateAgent`: an agent on the MatGate server; `CreateDesk`: a MatDesk, the desk part of the MatGate server and a Desk connection; `SampleData.DeskServer` answers their desk calls - queue, devices, computers, invitations - in the snapshots and every UI test) with pinned clock
  12.11.2026 14:32, version 1.0.0, computer ANNA-PC. A new page: add it to `Snapshot.cs` (and `FileNames`).
- **Short texts** (24.12.2026): a hint is one short sentence, two at most, and only where the label does not say it already - no paragraphs with background, exceptions or menu paths. A question before something is deleted and the warning about a changed host key keep what they need. A column of a page is a `PageColumn` (as wide as its MaxWidth, never as wide as its longest text).
- **Texts: German and English.** Every text a person reads is a pair, German first: `T("Speichern", "Save")` / `F("{0} Verbindungen", "{0} connections", n)` in `src/MatGate` (global static using of `MatDesktop.MatLanguage`; `MatLanguage.T` in a generic class with a type parameter `T`), the same in `src/MatGate.Core` (`CoreLanguage`), `{mat:T Speichern, Save}` in AXAML. `App.ApplyLanguage` (in `App.Initialize`, from `AppSettings.Language`; `App.LanguageForTests` first) sets the cultures of the process; `Program.Main` starts with `MatRestart.WaitForPrevious`. Data stays as it is: names of folders, connections and credentials, hosts, notes, the sample library (Büro, Kunden › Müller GmbH …), what a MatGate server or desk server sends, everything sent to the engine or a server (keys, clipboard, desk.* messages), SQL and file names on a server, log lines, problem reports, command line output (`--quiet`/`--configure` errors). The engine's English errors are shown as pairs (`SessionMessages`). Never change the German text of a pair without the tests (they read German: `GermanTexts` pins words and de-DE formats in both test projects; `MATGATE_TEST_SYSTEM_CULTURE=en-US` plays an English CI runner – run the tests once with it before a push); `LanguageTests` opens every page, form and tab in English and fails for a German word. Snapshots: `--language en` draws them in English (German without it); the self test runs in German.
- `MatGate.exe --self-test <report>` checks the published (trimmed) program; CI runs it after every Windows publish.
- **The MatCloud contract** (`src/MatGate.Core/MatCloud/`) is a COPY: change it in MatCloud, copy it with
  `node ../MatCloud/tools/contract-copy.js src/MatGate.Core`.
- **MatDesktop** (`src/MatGate/MatDesktop/`) is a COPY from MatDesign (0.6.8): never edit it here.
  The macOS menu of the program is MatDesktop's (`DisableDefaultApplicationMenuItems = true` in the MacOSPlatformOptions of `Program.BuildAvaloniaApp` – not `UseMatAppMenu()`: Avalonia keeps only the last options of a type –, `MatAppMenu.Install` in `App.Initialize`):
  "Über MatGate" opens the About page, "Einstellungen …" (⌘,) the settings page – both bring the main window to the front first –, "MatGate beenden" (⌘Q) the end of the tray's "Beenden".
- **Mat.Remote** is Matgate's: change it in Matgate (`Mat.Remote/`), push there, then move the submodule
  (`cd external/Matgate && git fetch && git checkout <commit>`; commit the new pointer here). Its namespaces are `Matgate.Display.*`;
  the way in is `ScreenBackends.Create(target, host)`.
- Icons: `cd tools && npm install && node render-icons.js` renders `branding/*.svg` into `branding/png` and `src/MatGate/Assets`.
- `MATGATE_DATA_DIR=<folder>` runs an own instance with its own data.
- `scripts/package-macos.sh` builds `MatGate.app`, the update zip and the dmg. `scripts/macho-uuid.pl` gives the program a UUID of its own before signing: all .NET programs share
  their apphost's, and macOS then takes MatGate for MatLauncher and never asks for "Lokales Netzwerk" (Apple TN3179; seen in the log of UserEventAgent, 22.12.2026).
- **Linux** (x86-64): `scripts/package-linux.sh` builds `MatGate-linux-x64.tar.gz` with its `install.sh` (no root, `~/.local/opt/MatGate`; the app's own values in
  `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an empty desktop in the CI job `linux`. Websites run in `Sessions/LinuxBrowser` (WebKitGTK 4.1).
  The three scripts and `LinuxApp.cs`, `LinuxWebView.cs`, `LinuxFiles.cs` (temporary files belong to one user) are COPIES from MatLauncher (`tools/linux`; package, places and limits: its docs/LINUX.md): never edit them here, change
  them there and run `node tools/linux/copy.mjs ../MatGateDesktop`.

## Map

```
external/Matgate        submodule: Matgate; MatGate uses only Mat.Remote.Contracts/ (Desk-API v1: DeskApi, DeskInfo, DeskOps, ScreenTiles) and Mat.Remote/ (RDP, VNC, sound, clipboard, H.264; ScreenLocal: monitors, drives,
                        files by path, IScreenMeter + TcpRoundTrip; Files/ RemoteFiles + FileOperations
                        for SFTP/FTP/SMB/WebDAV; Database/ DatabaseGateway for SQL Server/MySQL/PostgreSQL – no ASP.NET)
src/MatGate.Core       (no UI) models, business layer (static classes), infrastructure
  MatCloud/             COPY of MatCloud's contract 1.8.0 (CloudApps.Gate, general sync, sign-in, CloudHandoff)
  Models/               ServerSource (ONE server of the menu: its MatgateAccount and/or DeskAccount of the same address - nothing stored as such; ServerSourceKind, DeskView: NewConnection | Queue | Computers | Invites; ServerSourceCheck, DeskQueue, DeskComputer), DeskAccount (a desk server of this computer: Desk-API v1, its features as last asked - CanViewOnly -, token in the vault), Library (RemoteFolder, RemoteConnection (+ SessionOnMatgate, DeskAccountId, DeskServerUrl, DeskViewOnly, Url, RootPath, Database), StoredCredential, ConnectionProtocol
                        + ConnectionKind/ConnectionKinds (Screen, Terminal, Files, Web, Database; Matgate's names), ConnectVia, SessionQuality,
                        LibraryData + Tombstone + SyncMark, ConnectionQuery, PagedList), AgentModels (AgentStatus with its AgentServices as `/app/api/agent/<id>` says them, AgentSession = what an open connection shows -
                        RemoteConnection.Agent, never stored; RemoteConnection.Kind asks it -, AgentMonitors, InstalledAgent = the agent this app installed here, in AppSettings.Agent), AppSettings (MatgateAccount, CloudSettings; MinimizeToTray = "Anwendung ins Tray minimieren", off by default; the main window WindowX / WindowY / WindowWidth / WindowHeight / WindowMode – MatDesktop's MatWindowPlacement, only SettingsService.Remember writes it), MatgateLibrary
                        (+ MatgateConnectionDraft),
                        InstallerConfig, BusinessException
  Business/             LibraryService (folders + connections: checks, normalising per protocol, search/filter/sort/pages, tombstones,
                        Changed; Tree: the rows of the tree of the menu - with servers under heads (TreeSection): "Dieser Computer" (own folders and connections), "MatGate-Server"
                        (each server; signed in its "Verbindungen" - the folders and connections of its library copy, nothing taken over - and its desk pages), "MatDesk-Server"
                        (the desk pages: Neue Verbindung, Warteschlange with the number waiting, Meine Computer, Einladungen), then "Server hinzufügen"; without servers no heads), CredentialService (the vault: passwords via TokenStore, never synced), SessionTargets (connection →
                        Mat.Remote ScreenTarget; BackendAsync: engine or MatgateScreen), SshKeys (the private key of SSH/SFTP: a key file or a pasted key in the vault under an id made from the connection's, read as Matgate reads it - SshLogin; never synced, exported or on a command line), SshSession (SSH.NET: sign-in with password / key file / keyboard-interactive, pasted key / host keys via SshHostKeys + known_hosts.json, shell
                        "xterm-256color", through the relay "über Matgate"), SessionDisplay (RDP: the monitors of this computer
                        - "one", "all", "1,3" or the settings' default - and its folders as drives; never for VNC or a session on Matgate),
                        LocalNetworkAccess (macOS' "Lokales Netzwerk": IsBlockedAsync sends one UDP datagram to a local address of a direct connection - refused at once = MatGate is kept out, which the engine could only call "nicht erreichbar"; allowed it goes out even to a computer that is off; the first try makes macOS ask),
                        FileSession (RemoteFiles + FileOperations with MatGate's login, über
                        Matgate through the relay: DialHost/DialPort), DatabaseSession (DatabaseGateway with MatGate's login), QueryHistory
                        (query-history.json), WebSites (data folder per connection, Basic / Proxmox sign-in) + WebRelayProxy (127.0.0.1
                        proxy: the site through the relay, the rest direct), SshLauncher (the system terminal when the settings say so, no password on a command line), TransferService
                        (*.thixgate.json without passwords, *.rdp; a Desk connection of another computer is not imported without its account), AppSignIn (the browser sign-in with PKCE of both MatgateService and DeskServers), ServerSources (the servers of the menu as one list: All() merges the Matgate accounts and desk accounts by address - a MatGate server is one entry with both parts -, CheckAsync asks /app/api/desk/info and /health at once (a desk server of kind matdesk is never a Matgate), AddAsync sets up every part an address answers to, SaveAsync/DeleteAsync/SignInAsync/SignOutAsync on both parts - two browser sign-ins for a MatGate server, the Desk-API takes only its own token -, CompleteAsync at the start adds the part a server of an earlier version was missing; ServerSources.Desk.cs: the waiting queue GET /app/api/desk/sessions - kind quick only, kept in memory with the time and error, Changed, every 30 s from App -, ComputersAsync = GET /app/api/desk/devices + GET /app/api/desk/computers (feature computers) one row per Desk-ID, invitations POST/GET/DELETE /app/api/desk/invites (feature invites; without it only the ones made here, no taking back), ConnectionFor a Desk-ID opened unsaved (a fixed id per account + Desk-ID) or SaveToLibrary; a 401 signs the desk part out here), DeskServers (the desk accounts: /app/api/desk/info, sign-in as `client_id=matdesk` - the Desk-API takes no other app's token -, token in the vault; policy DisableMatgate covers it), MatgateService (accounts, /health, browser sign-in to /app/authorize,
                        library copy, take-over, writing back /app/api/connections; the server's features (`/app/api/me`) with every library, agents asked for with `?agents=1`), MatgateAgents (OpenAsync: asks the agent
                        what it offers and opens the first of screen, files, terminal - or the kind asked for -; the id of the session comes from account + connection + service, so a terminal finds its running program again),
                        AgentFileStore (IFileStore over `/app/api/files/<id>`), AgentTerminal (`/app/api/agent/<id>/terminal`; with SshSession the two ITerminalSession of the terminal view), AgentSetup ("Agent installieren": a token
                        made here goes to Matgate with a new private connection and to the agent in a file, AgentPackage + ElevatedAgent of the submodule - compiled in by link - load and install it; taken back when it fails; an agent
                        that is there already is never touched; "Agent entfernen" only for the one installed from here, on a Mac run from a checked copy: the agent up to 0.28.1 fails when it deletes the file it runs from; not on Linux), MatgateRelay (127.0.0.1 port → WebSocket
                        /app/api/relay/<id>), MatgateScreen (IScreenBackend of a session on Matgate: /app/api/screen/<id>; the picture as H.264 (picture=h264, screen.video, BT.601) when H264Codec
                        has its decoder, else (always on Linux: Cisco has no binary for it) screen.tiles = BGRX in zlib - many times the data; both acknowledged, a picture that cannot be decoded asks screen.key), H264Codec (Cisco's OpenH264, fetched from Cisco's server at the first session on Matgate, never part of our files; Cisco's conditions: SessionVideo switches it off, notice there and on the About page with the licence), PictureStretch (a video Matgate made smaller drawn over the whole desktop, bilinear), UltraLow ("Ultra sparsam" = quality "ultra", Matgate 0.105: only for a session on Matgate, kept in the settings of this computer - NEVER written into the shared library, installed versions could not read it; LooseQualityConverter reads unknown names as Auto) (of MatgateScreen: keys as screen.input; screen.auth answered to Matgate; the clipboard: every screen.clip.* goes to Matgate - text, pictures when screen.ready says clipImage "dib", never over MaxClipPayload (Matgate ends the session at a message over 1 MB from an app: "clipfailed" instead) -, screen.clip (text, image) and screen.clip.done come back, nothing while watching, no files); MatgateScreen.Desk.cs: its DESK MODE for a Desk connection, /app/api/desk/<id>/screen?picture=tiles - the same wire and tiles (ScreenTiles.Unpack of Mat.Remote.Contracts) plus the handshake desk.hello / desk.auth / desk.password / desk.accepted / desk.denied (DeskPhase, DeskScreenCallbacks, DeskDeniedException); no sound, clipboard, resize or quality there (plan step 9.2, the other computer shows its own size; the session view offers none of them and the full-screen menu neither "Anzeige" nor sound; Strg+Alt+Entf yes); the password question closes when the session ends; the MODES (step 10): the hello names "view" or "control" when the server lists `viewmode` (an account saved before the features were kept is asked again when "Nur ansehen" matters; a server without it refuses "Nur ansehen" before connecting), the mode that counts is `desk.accepted.mode` / `desk.mode` (never more than asked: control only as "granted"), in view nothing reaches the other computer (Input, Strg+Alt+Entf, clipboard dropped here - the host and the server drop it too), `RequestControl()` sends `desk.requestControl` once until answered, `DeskScreenCallbacks.ModeChanged`, `ModeText` the words of each reason, `view_unsupported` = the host cannot be watched only; ForAgent: the screen of an AGENT, /app/api/agent/<id>/screen, the wire of a session on Matgate with monitors to choose, the pointer as a picture and BT.709 instead, InputBlocked = a Mac that does not allow its agent mouse and keyboard yet (a notice in the view); HostInput: agents and desk hosts take "down" and
                        "extended" as true/false only; MatgateScreen.Lan.cs: PyroWave (Matgate's step 15) when AppSettings.SessionPyrowave is on (Einstellungen › Sitzungen, off by default) and the server lists `lan`: after screen.ready `screen.lan.request`, listen and dial (Matgate's DeskLan.cs and AgentWire.cs, compiled in by link - not all of Mat.Agent), the pictures as PyroWave on the direct connection only, acknowledgements and input there too, everything else over the server; it ends → tiles again, PictureText says how the picture comes and why not PyroWave (status details "Bildformat", chip "PyroWave"); the native library comes from Matgate's native/pyrowave by the RID (`IsRidAgnostic=false` in Directory.Build.props), the self test checks it; CloudSyncService (sign-in,
                        loop push → pull → long poll) - Syncs/SetParts: what goes through the cloud (CloudSettings.SyncLibrary, SyncCredentials; switched on again: LastRevision 0, catch up) + CloudSyncItems (collections folders/connections/credentials), SettingsService,
                        AccessPolicy, AutostartService, InstallService, InstallerOptions (installer.json – embedded, and as "installer" in the update manifest –: desktop shortcut, autostart (off), automatic updates, minimizeToTray (off); --quiet / --update / --configure with --desktop-shortcut / --autostart / --automatic-updates / --cli-path / --minimize-to-tray =yes|no, a wrong value = exit code 2), UpdateService (after an update asked for in the window it comes back with the window: a marker, TakeShowWindowAfterUpdate), MacAppBundle, SampleData
  Terminal/             TerminalBuffer (the xterm emulator: cells, colours, scroll regions, alternate screen, scrollback, replies; no UI), TerminalPalette
  Infrastructure/       LibraryStore (library.json + vault.json, atomic writes, the cloud's pending rows), MatgateStore (matgate/<account>.json), KnownHostsStore (known_hosts.json),
                        LoopbackCallback (the browser comes back to 127.0.0.1), SettingsStore, TokenStore
                        (DPAPI / Keychain, per SecretKind: Cloud, Vault, Matgate, Desk), CloudClient, AppPaths, AppInfo, AppClock, Log,
                        ProblemReports; the licences terminal servers issue to this computer and its id: AppPaths.RemoteDesktopLicenceDirectory (rdp-licenses), handed to the engine in App.Start
                        (`RdpLicenseStore.Default` - without it they are gone when MatGate ends and every start uses up another one); never synced
  Platform/             WindowActivation, ClipboardChanges (the clipboard's change number without opening it: GetClipboardSequenceNumber / NSPasteboard changeCount), Windows/ShellLink, Windows/EnvironmentChange
src/MatGate            (Avalonia app)
  App / Program         start-up, setup mode, single instance, tray, cloud sync; the end closes the sessions; MainWindow.ExitRequested ends it like the
                        tray's "Beenden"; a start in the background (--autostart, --tray) stays hidden only with MinimizeToTray on
  TrayBehavior          "Anwendung ins Tray minimieren" (AppSettings.MinimizeToTray, off by default; Title / Description = the words of the setup and
                        Einstellungen): on, the tray icon is shown and closing the main window only hides it; off, no tray icon (ApplyTrayIcon at start
                        and on SettingsService.Changed – the TrayIcon object stays, notifications are MatNotification windows) and closing the main
                        window ends MatGate with its sessions. macOS: ShowInDock = !MinimizeToTray at start, ApplyDock(windowShown) switches the
                        activation policy – when on, in the Dock only while a window is shown (the main window, or a session in a window of its own:
                        SessionHub keeps it there), always when off
  MainWindow            starts where it was (MatWindow.RestorePlacement: off the screens connected now centred in its default size, maximised or full screen again
                        on the screen where it was – else the primary one – with normal bounds that fit; PlacementChanged → SettingsService.Remember);
                        MatTitleBar (open sessions in the middle), the menu LibraryNav (in place of MatNav): the library as a tree with
                        Home (HomePage, the start page) and Alle Verbindungen (a folder shows its connections), below Zugangsdaten, Server | Einstellungen; foot: cloud state,
                        version = About; width at a splitter (remembered), folded a rail. Below the tree: Zugangsdaten, Server (Ctrl/Cmd+4) | Einstellungen; a server of the tree opens the server form, a desk page of it the DeskViewPage. Maximized, its content keeps OffScreenMargin away from the edges (else Windows cuts off the caption buttons and the status bar). Forms on top with a back stack (Zurück/Esc).
                        Ctrl/Cmd+0 Home, 1…4 (2: the folder page), +, , +N, +F, +B. The X, Alt+F4 and the title bar's close go through CloseToTrayOrExit
                        (on: hide; off: ExitRequested – with connected sessions and "Vor dem Schließen fragen" on only after the question of "Trennen",
                        once: SessionHub.ConfirmExitAsync; "Abbrechen" leaves everything open)
  Pages/                HomePage (search, open sessions, favourites, used last), ConnectionsPage (both: ViewSwitch "Liste | Kacheln", the look in Controls/ConnectionCards) + ConnectionForm (Allgemein | Anmeldung | Anzeige | Gateway | Notizen), FolderPages (list + form),
                        CredentialPages (list + form with Verwendung), ServerPages (ServersPage: MatGate servers and MatDesk in one list; ServerForm: Allgemein - name, address, Art, the sign-in of both parts - | Verbindungen of a MatGate server), DeskViewPage (a page of a desk server: Neue Verbindung, Warteschlange - read again every 15 s while shown -, Meine Computer, Einladungen),
                        MatgateConnectionForm (a connection IN Matgate: create/copy/change/delete as Matgate allows, password and key; ONE shared instance: a save belongs to the item it was started for - EditLayout.Opened -, and its result goes to the page shown now, Reported, when the form was left or shows another one), ServerConnectionsPage (the connections of a server or one of its folders,
                        as ConnectionsPage; opened from the tree), Controls/StorageChoice (Speicherort of a new connection: this computer or a server; MainWindow.KeepNewOn swaps the two forms, ConnectionEntry
                        takes along what was typed), SettingsPage (Allgemein | Sitzungen |
                        MatCloud | Updates | Erweitert), AboutPage
  Sessions/             TerminalView (draws a TerminalBuffer, keys via TerminalKeys, selection, clipboard - on Windows as Windows Terminal: Ctrl+C copies a selection and lets it go, else ^C; Ctrl+V pastes; Ctrl+Shift+C/V, Shift+Insert; Cmd+C/V on a Mac; a clipboard that fails is logged, never thrown -, mouse reports) for SSH in a SessionView;
                        ISessionPanel for the rest: FilesView (the file manager), DatabaseView (explorer - its width at a splitter, remembered; the right mouse button as in Management Studio: Oberste 100 Zeilen auswählen = DatabaseSession.SelectTop, run at once - + QueryDocument, RowsDocument,
                        DesignDocument; ResultGrids = Avalonia's DataGrid), WebPanel (IBrowser: WebView2Browser on Windows - package
                        Microsoft.Web.WebView2, core only, BuiltInComInteropSupport; WebKitBrowser on macOS through the Objective-C runtime - its web view is MatGateWebView, a WKWebView whose performKeyEquivalent: does the Edit menu's part (Cmd+C/V/X/A/Z, Shift+Cmd+Z: copy: … to the first responder) while the page has the keyboard; MatGate has no Edit menu: one in Avalonia's NativeMenu would take Cmd+C/V from Avalonia's own text fields);
                        SessionView (IScreenHost of Mat.Remote and ISshHost: draws the engine's picture into a WriteableBitmap on demand, pointer,
                        keys - numbers as doubles, EngineJson: a kind of number it does not know arrives as 0 -, sign-in dialog; the bar above: the name gives way (…), the way stays whole, the buttons an ActionBar (only icons when short); partial: .Clipboard both ways with text, pictures and files (a session on Matgate: text and pictures) - a copy here goes at once (ClipboardChanges polled while the view is shown, also on focus and window activation), counts only once the session answered screen.clip.done ("clipfailed" or no answer in ClipAnswerWait: sent again), Ctrl+V / Cmd+V syncs first and lets the engine paste (also while the copy is still on its way), Shift+Insert syncs and waits for the answer, then the key; each kind read in its own try, text before a picture, pictures in 256 KB pieces; a copy from the session is agreed only once written here; tests: BackendForTests, ClipboardChanges.SequenceForTests,
                        .Status the status bar below as in Matgate's web app (chips, spark, details with StatusGraph, the numbers in
                        the picture); über Matgate the latency in two legs - to Matgate (relay or socket) and Matgate → host (MatgateRelay.HostRoundTripAsync, screen.stats hostRtt), .Display "Anzeige" (size, quality - live über Matgate, else at the next connect -, sound) and
                        the way it goes, .FullScreen the connection bar as in Microsoft's Windows App (flush at the top edge,
                        menu + name + Minimieren/Vollbild beenden/Trennen; hidden until the pointer rests at the edge or touches the grip - the pointer is followed in the whole window, the bar stays while it is on or just below it - or always); AudioPlayer plays the sound:
                        waveOut on Windows, AudioQueue on macOS); SessionView.Desk: a Desk session's states ("Verbinde", "Kennwort", "Warte auf Bestätigung am anderen PC", "Abgelehnt") - the viewer is the same - plus the badge of the mode ("Nur ansehen" amber, "Steuern" green), the direction ("Sie sehen / Sie steuern <Name>" in the bar, tab tooltip and window title), "Steuerung anfordern", the notice at the bottom of the picture for the answers, "Stattdessen steuern" after `view_unsupported`; SessionView.Agent: the buttons Bildschirm | Dateien | Terminal for the other services of the same computer (each a session of its own) and its monitors; SessionView.LocalNetwork: before a direct session on macOS, kept out of the local network → "Warte auf Zugriff", one sentence (the owner wants no explanations there) and "Systemeinstellungen öffnen", polls and connects by itself once allowed (3 min, then "Neu verbinden"); SessionMessages (the engine's English errors as German/English pairs), the message and "Neu verbinden" as a card in the middle of the picture; SessionHub (where a session is: a tab right of the menu (default, like Royal TS) or a
                        SessionWindow; Abdocken/Andocken moves it without ending it - the window it leaves lays out first, else Avalonia throws "wrong LayoutManager"; full screen = a window, from a tab back into its tab when it ends; minimized it stays full screen and comes back so - on Windows minimized natively (Avalonia leaves full screen first) and put on its monitor again (WindowActivation.Minimize/Place); over several monitors = a
                        frameless window spanning them in pixels, again when the scaling changes, the bar in the middle of the main monitor; one chosen monitor = the system's full screen on it; SessionWindow.Span), SessionView.Monitors (RDP with the engine here, from two monitors on:
                        "Monitore" in both bars = Controls/MonitorSketch, SessionHub.UseMonitors keeps the choice with the connection and moves the session; the server follows in the same connection -
                        the engine's \`IScreenMonitors.SetMonitorsAsync\` over the Display Control channel, monitors must touch without a gap -, else MatGate connects again (FollowMonitorsAsync); the switcher
                        in a tab or window shows one monitor of the desktop or all: only the part copied from the picture (RegionOf) and the mouse's offset change, the server is not asked; full screen
                        always shows all; tests: \`SessionHub.MonitorsForTests\`, UiTests.Monitors, against xrdp \`Rdp_session_goes_over_two_monitors_and_back_while_it_runs\`), KeyMap (PhysicalKey → scancode for RDP, keysym for VNC), CommandKeys (a Mac in a Windows session, RDP only: Cmd+C/V/X/A/Z/Y are Ctrl+… there, Shift stays; Cmd alone a tap of the Windows key, Cmd+any other key Win+…; the Windows key goes down only once it is meant), SessionLauncher, NullScreenHost;
                        SessionView.Keys (Linux: X11 names no sign for ü ö ä ß @ € - the key waits for its text -, and an accent with its letter comes as text alone), LinuxDesk (a COPY like LinuxApp: files on the clipboard there)
  Controls/             ONE code base per control: LibraryNav (the menu) + ConnectionTree (the library as folders and connections, LibraryService.Tree),
                        ListLayout<T> (THE list page), EditLayout (THE create/update page), ListToolbar,
                        Pager, ActionBar, FormFields, FormErrors, InfoBar, IconLabel, KindSign (the coloured sign of a kind of connection), AgentSetupButton ("Agent installieren" / "Agent entfernen" on both pages of a server; says how it went with Told), StatePill/EmptyState, DataTable, Formats, Protocols
  Dialogs/ Setup/ Tray/ ConfirmDialog, PromptDialog, SignInDialog, PasswordDialog (the session password of another computer, Desk), ProblemReportDialog; MatGateSetup (Windows); TrayIcon (favourites + recent to connect)
tests/MatGate.Tests    core, sync, platform
tests/MatGate.UiTests  the UI headless, the end-to-end sessions (opt-in)
```

## Conventions

- **Microsoft C# coding conventions**, file-scoped namespaces, `_camelCase` fields, human-readable names, early returns, no needless nesting.
- **Business layer = static classes.** The UI never touches LibraryStore, files, registry or HTTP; validation **and permission checks**
  (AccessPolicy: LockConfiguration, DisableCloud, DisableUpdates, DisableMatgate, DisableSavedPasswords) live in the business layer.
  Errors are `BusinessException(message, field)`; forms show them at the field (`EditLayout.Run`).
- **Secrets:** a password (and a pasted SSH key, SshKeys) lives only in the vault (TokenStore: Windows DPAPI value in vault.json, macOS Keychain; kinds Cloud, Vault, Matgate, Desk). Never in library.json,
  an export, the cloud, a log or a command line. The cloud gets `HasPassword = false`; "is a password here" is per computer.
- **Sync rules:** general sync of MatCloud, app `gate`; last writer wins by UpdateDate; deletions are tombstones until the cloud has them;
  "last used" stays per computer; a Matgate account is per computer (unknown here → the connection goes direct). "Über Matgate" names
  the account AND the connection in that Matgate (`MatgateConnectionId`): the relay opens only host and port of a Matgate connection.
  The Matgate token and library copy never sync. A password or private key goes to Matgate only when the user types it for a connection
  IN Matgate (MatgateConnectionForm, from Matgate 0.103 on: MatgateService.TakesLogin): it is sent and forgotten - never kept, logged or shown here
  (the library only says hasPassword/hasPrivateKey), never the saved password of this computer. A change sends only the fields the person
  changed, compared with the item the form showed (SaveConnectionAsync, seen); a connection taken over from it follows in the fields it still had from the server
  (UpdateTakenOver) - "Verbinden" in the lists opens the taken-over one, in the form what was just saved. LockConfiguration locks a server's connections here too;
  a session on Matgate signs in with Matgate's login - only what the user types when Matgate asks goes there, and is not kept here).
  A desk account is per computer too: a Desk connection carries the account id AND the server address (DeskServerUrl), and finds this computer's account by the address (DeskServers.Resolve; the cloud, import and opening all use it; one that has no account here says so when opened and can still be edited); the session password of another computer
  is typed per session, checked by that computer, never kept here; the person at the other computer is always asked.
- **Agents live on their server only:** never in the own library, the cloud, an export or a file (installed versions could not read the kind; LibraryService refuses it), never copied or taken over. The form changes name, folder
  and notes; a new one comes only from "Agent installieren". Its token is made, sent and forgotten - never shown, logged or kept here. What of an agent somebody may use, Matgate decides.
- **Engine:** never fork Mat.Remote here – a change goes to Matgate first ("Matgate first") and arrives by moving the submodule.
- **UI rules (the owner's):** CRUD = list page (`ListLayout`) + create/update page with delete (`EditLayout`); toolbar above lists
  (search, filter, sort); pager below the list; actions below, left-aligned, positive to negative, delete with a gap; the right mouse button on a list row offers the same actions as a menu (ActionBar.ServeAsMenuOf); buttons in one row
  (Speichern, …, Zurück … Löschen); icons where they help; reusable controls in Controls/ (several on one page work: no static state);
  hide what does not apply (domain only for RDP, key file only for SSH, display tab not for SSH); tabs for areas of one item; cards keep
  their distance; About from the version bottom left; the menu IS the library as a tree (LibraryNav; MatNav is not used); an ActionBar that does not fit shows
  the icons of its buttons (after the first) before it wraps. Colours only from MatDesktop's theme; MatGate's accent is `#0A7D57` (the colour of its icon, Matthix.Apps docs/ICONS.md).
  The one exception: the sign of a kind of connection (`Controls/KindSign`: RDP blue, SSH violet, VNC magenta, SFTP orange …) has the symbol and the colour it has on MatGate's
  page (matgate.css `--proto-…`, HtmlViews.Icon) and in the app for iPhone (ProtocolSign) - the owner's wish, 24.12.2026; Desk and Agent have MatGate's own green. A change there is made in all three.
- **Platforms:** one code base; differences behind `OperatingSystem.IsWindows()/IsMacOS()`. macOS cannot be checked from Windows: CI
  builds and tests it.
- Edit text files with the editor tools (UTF-8): Windows PowerShell 5.1 `Get-Content`/`Set-Content` double-encode umlauts.

## Versioning, branches, CI

- `Directory.Build.props` holds major/minor. CI sets `Channel`, `BuildNumber` (GitHub run number), `BuildDate`: release
  `0.1.42-20261126` (main), nightly `nightly-43-20261126` (dev), local `local-20261126` (everything else).
- Branches: `main` = release, `dev` = nightly. **Commits are authored by Matthias Schmoldt only – no co-author trailers, no other
  names (also not in branch names), no "generated with" lines.**
- `.github/workflows/desktop.yml` (every branch; publishing only main/dev): checkout with submodules; Windows (`dotnet test`, publish
  win-x64 single file, self test, `MatGateSetup.exe`), macOS (test, publish osx-arm64/osx-x64, `scripts/package-macos.sh`), Linux (test, publish linux-x64, `package-linux.sh` → tar.gz, `smoke-linux.sh`), publish
  (manifest `matgate-update.json` with the packages of both systems; rolling releases `release-channel` / `nightly-channel`; main also
  `v<version>`). `publish` needs a green Windows, macOS and Linux job (no release without the packages of every system).
