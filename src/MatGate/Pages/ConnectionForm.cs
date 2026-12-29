using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;
using MatGate.Sessions;

namespace MatGate.Pages;

/// <summary>
/// Create / update a connection. Tabs: Allgemein (name, protocol, address, port, folder, favourite) | Anmeldung (saved credentials or
/// own user, domain for RDP, key file or pasted key for SSH) | Anzeige (RDP/VNC: quality, resolution, keyboard, certificate) | Gateway (direct or
/// through a Matgate) | Notizen. A new one can be kept on a MatGate server instead (<see cref="StorageChoice"/>: the form changes to
/// <see cref="MatgateConnectionForm"/> with what was typed). Fields that do not apply to the protocol are hidden. Buttons: Speichern, Verbinden, Zurück … Löschen.
/// </summary>
public sealed class ConnectionForm : UserControl
{
    public static IReadOnlyList<(uint Id, string Name)> KeyboardLayouts =>
    [
        (0x407, T("Deutsch", "German")), (0x807, T("Deutsch (Schweiz)", "German (Switzerland)")), (0xC07, T("Deutsch (Österreich)", "German (Austria)")), (0x409, T("Englisch (USA)", "English (US)")),
        (0x809, T("Englisch (Großbritannien)", "English (UK)")), (0x40C, T("Französisch", "French")), (0x410, T("Italienisch", "Italian")), (0x40A, T("Spanisch", "Spanish")), (0x413, T("Niederländisch", "Dutch")),
    ];

    private static string[] Qualities => [T("Flüssig (60 Bilder/s)", "Smooth (60 fps)"), T("Mittel (30 Bilder/s)", "Medium (30 fps)"), T("Wenig Daten (20 Bilder/s)", "Low data (20 fps)"), T("Schnellste Reaktion (weniger Farben)", "Fastest response (fewer colors)")];

    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new();
    private readonly StorageChoice _storage = new();
    private readonly ComboBox _protocol = new() { ItemsSource = Protocols.Names, MinWidth = 260 };
    private readonly TextBox _host = new() { Watermark = T("server.example.com oder 192.168.1.10", "server.example.com or 192.168.1.10") };
    private readonly TextBox _deskId = new() { Watermark = "123 456 789", Width = 200, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
    private readonly ComboBox _deskAccount = new() { MinWidth = 320 };
    private readonly MatDesktop.MatFormField _deskIdField;
    private readonly MatDesktop.MatFormField _deskAccountField;
    private readonly ComboBox _deskMode = new() { ItemsSource = new[] { T("Steuern", "Control"), T("Nur ansehen", "View only") }, MinWidth = 320 };
    private readonly MatDesktop.MatFormField _deskModeField;
    private readonly TabItem _signInTab;
    private readonly TabItem _gatewayTab;
    private IReadOnlyList<DeskAccount> _deskAccounts = [];
    private readonly TextBox _port = new() { Width = 140 };
    private readonly ComboBox _folder = new() { MinWidth = 320 };
    private readonly ToggleSwitch _favorite = new() { OnContent = "", OffContent = "" };
    private readonly ComboBox _credential = new() { MinWidth = 320 };
    private readonly TextBox _user = new();
    private readonly TextBox _domain = new();
    private readonly TextBox _keyFile = new() { Watermark = "~/.ssh/id_ed25519" };
    private readonly TextBox _keyText = new() { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.NoWrap, MinHeight = 110, MaxHeight = 220, FontFamily = new Avalonia.Media.FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), FontSize = 12, IsUndoEnabled = false };
    private readonly CheckBox _removeKey = new() { Content = T("Gespeicherten Schlüssel entfernen", "Remove the saved key") };
    private readonly TextBox _url = new() { Watermark = "https://intranet.example.com" };
    private readonly TextBox _rootPath = new() { Watermark = T("/home/anna oder freigabe/ordner", "/home/anna or share/folder") };
    private readonly TextBox _database = new() { Watermark = T("Leer: alle, die der Benutzer sehen darf", "Empty: all the user may see") };
    private readonly MatDesktop.MatFormField _urlField;
    private readonly MatDesktop.MatFormField _rootField;
    private readonly MatDesktop.MatFormField _databaseField;
    private readonly Control _addressRow;
    private readonly Control _generalCertificateRow;
    private readonly ToggleSwitch _generalCertificate = new() { OnContent = "", OffContent = "" };
    private readonly Button _browseKey = Ui.Button("folder-open", T("Durchsuchen …", "Browse …"));
    private readonly ComboBox _quality = new() { ItemsSource = Qualities, MinWidth = 320 };
    private readonly TextBox _resolution = new() { Watermark = T("auto, native oder 1920x1080", "auto, native or 1920x1080"), Width = 320, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
    private readonly ComboBox _keyboard = new() { ItemsSource = KeyboardLayouts.Select(layout => layout.Name).ToList(), MinWidth = 260 };
    private readonly ToggleSwitch _ignoreCertificate = new() { OnContent = "", OffContent = "" };
    private bool _certificateChosen;
    private bool _settingCertificate;
    private readonly ComboBox _via = new() { MinWidth = 320 };
    private readonly ComboBox _matgateConnection = new() { MinWidth = 320 };
    private readonly ToggleSwitch _sessionOnMatgate = new() { OnContent = "", OffContent = "" };
    private readonly Control _sessionOnMatgateRow;
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 140 };
    private readonly TextBox _tags = new() { Watermark = T("z. B. Kunde, Produktion", "e.g. customer, production") };
    private readonly Button _connect = Ui.Button("play", T("Verbinden", "Connect"));
    private readonly MatDesktop.MatFormField _domainField;
    private readonly MatDesktop.MatFormField _userField;
    private readonly MatDesktop.MatFormField _keyField;
    private readonly MatDesktop.MatFormField _keyTextField;
    private readonly MatDesktop.MatFormField _matgateField;
    private readonly TabItem _displayTab;
    private readonly Control _keyboardRow;
    private readonly Control _certificateRow;
    private readonly ComboBox _monitorMode = new() { MinWidth = 320, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, ItemsSource = new[] { T("Wie in den Einstellungen", "As in the settings"), T("Ein Monitor (das Fenster)", "One monitor (the window)"), T("Alle Monitore", "All monitors"), T("Ausgewählte Monitore", "Selected monitors") } };
    private readonly StackPanel _monitorChoices = new() { Spacing = 6, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
    private readonly Control _monitorRow;
    private readonly ComboBox _driveMode = new() { MinWidth = 320, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, ItemsSource = new[] { T("Keine", "None"), T("Alle Laufwerke dieses Computers", "All drives of this computer"), T("Bestimmte Ordner", "Specific folders") } };
    private readonly TextBox _driveFolders = new() { AcceptsReturn = true, MinHeight = 80, MaxWidth = 640, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, MinWidth = 520, Watermark = T("Ein Ordner je Zeile", "One folder per line"), Margin = new Avalonia.Thickness(0, 8, 0, 0) };
    private readonly Button _addFolder = Ui.Button("folder-open", T("Ordner hinzufügen …", "Add folder …"));
    private readonly Control _driveRow;
    private readonly List<CheckBox> _monitorChecks = [];
    private readonly ToggleSwitch _playSound = new() { OnContent = "", OffContent = "" };
    private readonly Control _soundRow;
    private IReadOnlyList<RemoteFolder> _folders = [];
    private IReadOnlyList<StoredCredential> _credentials = [];
    private IReadOnlyList<MatgateAccount> _accounts = [];
    private IReadOnlyList<MatgateConnectionItem> _matgateItems = [];
    private Guid? _matgateKeep;
    private RemoteConnection? _existing;
    private Guid? _newFolder;

    public ConnectionForm()
    {
        var fields = _layout.Fields;
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_host, T("Adresse", "Address"));
        AutomationProperties.SetName(_port, "Port");
        AutomationProperties.SetName(_deskId, T("Desk-ID", "Desk ID"));
        AutomationProperties.SetName(_deskAccount, T("Desk-Konto", "Desk account"));
        AutomationProperties.SetName(_deskMode, T("Modus der Desk-Verbindung", "Mode of the Desk connection"));
        _protocol.SelectionChanged += (_, _) => ApplyProtocol();
        _credential.SelectionChanged += (_, _) => ApplyProtocol();
        _via.SelectionChanged += (_, _) => ApplyGateway();
        _browseKey.Click += async (_, _) => await BrowseKeyAsync();

        var general = _layout.AddTab(T("Allgemein", "General"));
        var signIn = _signInTab = _layout.AddTab(T("Anmeldung", "Sign-in"));
        _displayTab = _layout.AddTab(T("Anzeige", "Display"));
        var gateway = _gatewayTab = _layout.AddTab("Gateway");
        var notes = _layout.AddTab(T("Notizen", "Notes"));

        _userField = fields.Add(nameof(RemoteConnection.UserName), T("Benutzername", "User name"), _user, tab: signIn);
        _domainField = fields.Add(nameof(RemoteConnection.Domain), T("Domäne", "Domain"), _domain, T("Leer bei lokalen Konten; sonst z. B. FIRMA.", "Empty for local accounts; otherwise e.g. COMPANY."), signIn);
        _keyField = fields.Add(nameof(RemoteConnection.KeyFile), T("Schlüsseldatei", "Key file"), new DockPanel { Children = { Ui.Docked(_browseKey, Dock.Right), _keyFile } },
            T("Eine Datei dieses Computers mit dem privaten Schlüssel (optional).", "A file on this computer with the private key (optional)."), signIn);
        AutomationProperties.SetName(_keyText, T("SSH-Schlüssel", "SSH key"));
        _keyTextField = fields.Add(SshKeys.Field, T("SSH-Schlüssel", "SSH key"), new StackPanel { Spacing = 8, Children = { _keyText, _removeKey } },
            T("Oder den privaten Schlüssel hier einfügen; das Passwort ist dann seine Passphrase.",
                "Or paste the private key here; the password is then its passphrase."), signIn);
        _keyboardRow = FormFields.Row(T("Tastatur", "Keyboard"), T("Das Tastaturlayout, das der Server für diese Sitzung annimmt.", "The keyboard layout the server assumes for this session."), _keyboard);
        AutomationProperties.SetName(_url, T("Adresse der Website", "Website address"));
        AutomationProperties.SetName(_rootPath, T("Startordner", "Start folder"));
        AutomationProperties.SetName(_database, T("Datenbank", "Database"));
        _urlField = fields.Add(nameof(RemoteConnection.Url), T("Adresse der Website", "Website address"), _url, T("Ohne http(s):// nimmt MatGate https.", "Without http(s):// MatGate uses https."), general);
        _rootField = fields.Add(nameof(RemoteConnection.RootPath), T("Startordner", "Start folder"), _rootPath, T("Der Ordner, in dem die Verbindung beginnt (SMB: Freigabe/Ordner).", "The folder the connection starts in (SMB: share/folder)."), general);
        _databaseField = fields.Add(nameof(RemoteConnection.Database), T("Datenbank", "Database"), _database, tab: general);
        // A switch among fields: no line below, the room a field leaves before the next one.
        _generalCertificateRow = FormFields.SwitchRow(T("Zertifikat nicht prüfen", "Do not check the certificate"), T("Für Server mit selbst ausgestelltem Zertifikat (SQL Server: TrustServerCertificate).", "For servers with a self-signed certificate (SQL Server: TrustServerCertificate)."), _generalCertificate, isLast: true);
        _generalCertificateRow.Margin = new Avalonia.Thickness(0, 0, 0, 14);
        _generalCertificate.IsCheckedChanged += (_, _) => _ignoreCertificate.IsChecked = _generalCertificate.IsChecked;
        _ignoreCertificate.IsCheckedChanged += (_, _) =>
        {
            _generalCertificate.IsChecked = _ignoreCertificate.IsChecked;
            _certificateChosen |= !_settingCertificate;
        };
        _certificateRow = FormFields.SwitchRow(T("Zertifikat nicht prüfen", "Do not check the certificate"), T("Die meisten Server haben ein selbst ausgestelltes Zertifikat.", "Most servers have a self-signed certificate."), _ignoreCertificate, isLast: true);
        AutomationProperties.SetName(_monitorMode, T("Monitore", "Monitors"));
        AutomationProperties.SetName(_driveMode, T("Laufwerke", "Drives"));
        AutomationProperties.SetName(_driveFolders, T("Freigegebene Ordner", "Shared folders"));
        _monitorMode.SelectionChanged += (_, _) => _monitorChoices.IsVisible = _monitorMode.SelectedIndex == 3;
        _driveMode.SelectionChanged += (_, _) => _driveFolders.IsVisible = _addFolder.IsVisible = _driveMode.SelectedIndex == 2;
        _addFolder.Click += async (_, _) => await AddFolderAsync();
        _monitorRow = fields.Add(nameof(RemoteConnection.Monitors), T("Monitore", "Monitors"), new StackPanel { Children = { _monitorMode, _monitorChoices } },
            T("Mehrere Monitore: Vollbild über alle gewählten.",
                "Several monitors: full screen across all chosen ones."), _displayTab);
        AutomationProperties.SetName(_playSound, T("Ton abspielen", "Play sound"));
        _soundRow = FormFields.SwitchRow(T("Ton abspielen", "Play sound"), T("Der Ton kommt aus den Lautsprechern dieses Computers.", "The sound comes from this computer’s speakers."), _playSound);
        _driveRow = fields.Add(nameof(RemoteConnection.Drives), T("Laufwerke", "Drives"),
            new StackPanel { Children = { _driveMode, _driveFolders, new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Margin = new Avalonia.Thickness(0, 8, 0, 0), Children = { _addFolder } } } },
            F("Diese Ordner erscheinen im Explorer des Remote-PCs („… auf {0}“).",
                "These folders appear in the remote PC’s Explorer (“… on {0}”).",
                MatGate.Core.Infrastructure.AppInfo.MachineName), _displayTab);

        _storage.Chosen = place =>
        {
            if (place is { } account)
            {
                KeepOnServer?.Invoke(account);
            }
        };
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _storage.Field,
            fields.Add(nameof(RemoteConnection.Name), "Name", _name, T("So erscheint die Verbindung in der Liste.", "How the connection appears in the list."), general),
            fields.Add(nameof(RemoteConnection.Protocol), T("Protokoll", "Protocol"), _protocol, tab: general),
            _addressRow = FormFields.AddressAndPort(
                fields.Add(nameof(RemoteConnection.Host), T("Adresse", "Address"), _host, T("Rechnername oder IP-Adresse", "Computer name or IP address"), general),
                fields.Add(nameof(RemoteConnection.Port), "Port", _port, T("Leer: Standard", "Empty: default"), general)),
            _deskIdField = fields.Add("DeskId", T("Desk-ID", "Desk ID"), _deskId, T("Die neun Ziffern, die der andere PC anzeigt (oder die ein Gerät auf dem Server hat).", "The nine digits the other PC shows (or that a device has on the server)."), general),
            _deskAccountField = fields.Add(nameof(RemoteConnection.DeskAccountId), T("Konto", "Account"), _deskAccount, T("Der Server, bei dem diese Desk-ID liegt.", "The server this Desk ID belongs to."), general),
            _deskModeField = fields.Add(nameof(RemoteConnection.DeskViewOnly), T("Modus", "Mode"), _deskMode,
                T("Nur ansehen: Du siehst zu und kannst die Steuerung später anfordern.",
                    "View only: you watch and can ask for control later."), general),
            _urlField,
            _rootField,
            _databaseField,
            _generalCertificateRow,
            fields.Add(nameof(RemoteConnection.FolderId), T("Ordner", "Folder"), _folder, tab: general),
            FormFields.SwitchRow(T("Favorit", "Favorite"), T("Favoriten lassen sich in der Liste herausfiltern.", "You can filter favorites in the list."), _favorite, isLast: true),
        ]);
        EditLayout.ColumnOf(signIn).Children.AddRange(
        [
            fields.Add(nameof(RemoteConnection.CredentialId), T("Zugangsdaten", "Credentials"), _credential,
                T("Ohne gespeicherte Zugangsdaten fragt die App beim Verbinden nach dem Passwort.", "Without saved credentials the app asks for the password when connecting."), signIn),
            _userField,
            _domainField,
            _keyField,
            _keyTextField,
        ]);
        EditLayout.ColumnOf(_displayTab).Children.AddRange(
        [
            fields.Add(nameof(RemoteConnection.Quality), T("Bildqualität", "Picture quality"), _quality, T("Die Stufen der Engine des MatGate-Servers.", "The levels of the MatGate server’s engine."), _displayTab),
            fields.Add(nameof(RemoteConnection.Resolution), T("Auflösung", "Resolution"), _resolution, T("auto: folgt dem Fenster · native: wie der Server sie hat · oder feste Größe", "auto: follows the window · native: as the server has it · or a fixed size"), _displayTab),
            _monitorRow,
            _driveRow,
            _soundRow,
            _keyboardRow,
            _certificateRow,
        ]);
        _matgateField = fields.Add(nameof(RemoteConnection.MatgateConnectionId), T("Verbindung auf dem MatGate-Server", "Connection on the MatGate server"), _matgateConnection,
            T("Der MatGate-Server verbindet; Benutzer und Passwort kommen von hier.", "The MatGate server connects; user and password come from here."), gateway);
        _sessionOnMatgateRow = FormFields.SwitchRow(T("Sitzung auf dem MatGate-Server", "Session on the MatGate server"),
            T("Der MatGate-Server verbindet mit der Anmeldung, die dort gespeichert ist.",
                "The MatGate server connects with the sign-in saved there."),
            _sessionOnMatgate, isLast: true);
        _matgateConnection.SelectionChanged += (_, _) => ApplyWatchOnly();
        EditLayout.ColumnOf(gateway).Children.AddRange(
        [
            fields.Add(nameof(RemoteConnection.MatgateAccountId), T("Verbinden über", "Connect via"), _via,
                T("Direkt von diesem Computer oder über einen MatGate-Server.", "Directly from this computer or through a MatGate server."), gateway),
            _matgateField,
            _sessionOnMatgateRow,
        ]);
        EditLayout.ColumnOf(notes).Children.AddRange(
        [
            fields.Add(nameof(RemoteConnection.Notes), T("Notiz", "Note"), _notes, tab: notes),
            fields.Add(nameof(RemoteConnection.Tags), T("Schlagwörter", "Tags"), _tags, T("Durch Komma getrennt; die Suche findet sie.", "Separated by commas; the search finds them."), notes),
        ]);

        _layout.Extra.Children.Add(_connect);
        _layout.Save.Click += (_, _) =>
        {
            if (TrySave() is { } saved)
            {
                Leave(F("„{0}“ wurde gespeichert.", "“{0}” was saved.", saved.Name));
            }
        };
        _connect.Click += async (_, _) =>
        {
            if (TrySave() is { } saved)
            {
                try
                {
                    await SessionLauncher.OpenAsync(saved, Ui.WindowOf(this));
                }
                catch (BusinessException exception)
                {
                    _layout.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }
        };
        _layout.Back.Click += (_, _) => Leave(null);
        _layout.Delete.Click += async (_, _) =>
        {
            if (_existing is { } connection && await DeleteAsync(this, connection, _layout.Message.Show))
            {
                Leave(F("„{0}“ wurde gelöscht.", "“{0}” was deleted.", connection.Name));
            }
        };
        Content = _layout;
    }

    /// <summary>Called when the form is left (the message for the list, null: nothing to say).</summary>
    public Action<string?>? Closed { get; set; }

    /// <summary>A MatGate server was chosen for a new connection: the main window shows its form with what was typed.</summary>
    public Action<Guid>? KeepOnServer { get; set; }

    public StorageChoice Storage => _storage;

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public TextBox HostBox => _host;

    public ComboBox ProtocolChoice => _protocol;

    public TextBox DeskIdBox => _deskId;

    public ComboBox DeskAccountChoice => _deskAccount;

    /// <summary>"Steuern" or "Nur ansehen" of a Desk connection (tests).</summary>
    public ComboBox DeskModeChoice => _deskMode;

    public Control AddressRow => _addressRow;

    public ComboBox FolderChoice => _folder;

    public TabItem DisplayTab => _displayTab;

    public MatDesktop.MatFormField DomainField => _domainField;

    public MatDesktop.MatFormField KeyFileField => _keyField;

    public TextBox NotesBox => _notes;

    public ComboBox QualityChoice => _quality;

    /// <summary>What was typed for a new connection, for the form of a server.</summary>
    public ConnectionEntry Typed()
    {
        var folder = _folder.SelectedIndex > 0 && _folder.SelectedIndex <= _folders.Count ? _folders[_folder.SelectedIndex - 1] : null;
        return new ConnectionEntry
        {
            Name = _name.Text ?? "",
            Protocol = (ConnectionProtocol)Math.Max(0, _protocol.SelectedIndex),
            Host = _host.Text ?? "",
            Port = _port.Text ?? "",
            Folder = PathOf(folder),
            UserName = _credential.SelectedIndex > 0 ? "" : _user.Text ?? "",
            Domain = _credential.SelectedIndex > 0 ? "" : _domain.Text ?? "",
            PrivateKey = _keyText.Text ?? "",
            Url = _url.Text ?? "",
            RootPath = _rootPath.Text ?? "",
            Database = _database.Text ?? "",
            Notes = _notes.Text ?? "",
            KeyboardLayout = KeyboardLayouts[Math.Max(0, _keyboard.SelectedIndex)].Id,
            IgnoreCertificate = _certificateChosen ? _ignoreCertificate.IsChecked : null,
        };
    }

    /// <summary>Takes over what was typed in the form of a server; the rest stays as it is here (a folder only when it exists here too).</summary>
    public void Take(ConnectionEntry entry)
    {
        _storage.Show(MatgateService.AccountsForNew(), null);
        _name.Text = entry.Name;
        _protocol.SelectedIndex = (int)entry.Protocol;
        _host.Text = entry.Host;
        _port.Text = entry.Port;
        if (_folders.ToList().FindIndex(folder => string.Equals(PathOf(folder), entry.Folder, StringComparison.CurrentCultureIgnoreCase)) is >= 0 and var index)
        {
            _folder.SelectedIndex = index + 1;
        }

        if (_credential.SelectedIndex <= 0)
        {
            _user.Text = entry.UserName;
            _domain.Text = entry.Domain;
        }

        _keyText.Text = entry.PrivateKey;
        _url.Text = entry.Url;
        _rootPath.Text = entry.RootPath;
        _database.Text = entry.Database;
        _notes.Text = entry.Notes;
        if (KeyboardLayouts.ToList().FindIndex(layout => layout.Id == entry.KeyboardLayout) is >= 0 and var keyboard)
        {
            _keyboard.SelectedIndex = keyboard;
        }

        if (entry.IgnoreCertificate is { } ignore)
        {
            _ignoreCertificate.IsChecked = ignore;
            _certificateChosen = true;
        }
    }

    /// <summary>A pasted key leaves its box (the form was left).</summary>
    public void ForgetSecrets() => _keyText.Text = "";

    // The folder as a server writes it: "Kunden/Müller GmbH".
    private static string PathOf(RemoteFolder? folder) =>
        folder is null ? "" : string.Join('/', LibraryService.FolderChain(folder.Id).Select(id => LibraryService.FindFolder(id)?.Name.Replace('/', '-')));

    /// <summary>Shows a connection (null: a new one, in <paramref name="folderId"/>).</summary>
    public void Load(Guid? connectionId, Guid? folderId = null)
    {
        _layout.Reset();
        _existing = connectionId is { } id ? LibraryService.FindConnection(id) : null;
        _newFolder = folderId;
        var connection = _existing ?? new RemoteConnection { FolderId = folderId };
        var locked = AccessPolicy.IsConfigurationLocked;

        _folders = [.. LibraryService.Folders().OrderBy(folder => LibraryService.FolderPath(folder.Id), StringComparer.CurrentCultureIgnoreCase)];
        _folder.ItemsSource = new[] { T("Kein Ordner", "No folder") }.Concat(_folders.Select(folder => LibraryService.FolderPath(folder.Id))).ToList();
        _credentials = CredentialService.List();
        _credential.ItemsSource = new[] { T("Keine – Benutzer hier angeben", "None – enter the user here") }.Concat(_credentials.Select(credential =>
            $"{credential.Name} ({(credential.Domain.Length > 0 ? credential.Domain + "\\" : "")}{credential.UserName})")).ToList();
        _accounts = AccessPolicy.IsMatgateDisabled ? [] : MatgateService.Accounts();
        _via.ItemsSource = new[] { T("Direkt", "Direct") }.Concat(_accounts.Select(account => F("MatGate-Server „{0}“", "MatGate server “{0}”", account.Name))).ToList();
        _deskAccounts = AccessPolicy.IsMatgateDisabled ? [] : DeskServers.Accounts();
        _deskAccount.ItemsSource = _deskAccounts.Select(account => $"{account.Name} ({DeskServers.DisplayKind(account.Kind)})").ToList();

        if (_existing is null)
        {
            _storage.Show(MatgateService.AccountsForNew(), null);
        }
        else
        {
            _storage.Hide();
        }

        _name.Text = connection.Name;
        _protocol.SelectedIndex = (int)connection.Protocol;
        _host.Text = connection.Protocol.IsDesk() ? "" : connection.Host;
        _deskId.Text = connection.Protocol.IsDesk() ? Mat.Remote.Contracts.Desk.DeskApi.FormatId(connection.Host) : "";
        _deskAccount.SelectedIndex = connection.DeskAccountId is not null || connection.DeskServerUrl.Length > 0
            ? _deskAccounts.ToList().FindIndex(item => item.Id == DeskServers.Resolve(connection.DeskAccountId, connection.DeskServerUrl)?.Id)
            : _deskAccounts.Count == 1 ? 0 : -1;
        _deskMode.SelectedIndex = connection.DeskViewOnly ? 1 : 0;
        _port.Text = connection.Port > 0 ? connection.Port.ToString(CultureInfo.InvariantCulture) : "";
        _folder.SelectedIndex = connection.FolderId is { } folder ? _folders.ToList().FindIndex(item => item.Id == folder) + 1 : 0;
        _favorite.IsChecked = connection.IsFavorite;
        _credential.SelectedIndex = connection.CredentialId is { } credentialId ? _credentials.ToList().FindIndex(item => item.Id == credentialId) + 1 : 0;
        _user.Text = connection.UserName;
        _domain.Text = connection.Domain;
        _keyFile.Text = connection.KeyFile;
        var keyStored = _existing is not null && SshKeys.IsStored(_existing.Id);
        _keyText.Text = "";
        _keyText.Watermark = keyStored ? T("Gespeichert – leer lassen, um ihn zu behalten", "Saved – leave empty to keep it") : "-----BEGIN OPENSSH PRIVATE KEY----- …";
        _removeKey.IsChecked = false;
        _removeKey.IsVisible = keyStored;
        _url.Text = connection.Url;
        _rootPath.Text = connection.RootPath;
        _database.Text = connection.Database;
        _quality.SelectedIndex = (int)connection.Quality;
        _resolution.Text = connection.Resolution;
        _keyboard.SelectedIndex = Math.Max(0, KeyboardLayouts.ToList().FindIndex(layout => layout.Id == connection.KeyboardLayout));
        LoadMonitors(connection.Monitors);
        _playSound.IsChecked = connection.PlaySound;
        _driveMode.SelectedIndex = connection.Drives.Trim() == "*" ? 1 : connection.Drives.Trim().Length > 0 ? 2 : 0;
        _driveFolders.Text = connection.Drives.Trim() == "*" ? "" : connection.Drives;
        _ignoreCertificate.IsChecked = connection.IgnoreCertificate;
        _generalCertificate.IsChecked = connection.IgnoreCertificate;
        _certificateChosen = false;
        _via.SelectedIndex = connection.Via == ConnectVia.Matgate && connection.MatgateAccountId is { } account
            ? Math.Max(0, _accounts.ToList().FindIndex(item => item.Id == account) + 1)
            : 0;
        _matgateKeep = connection.MatgateConnectionId;
        _matgateConnection.SelectedIndex = -1;
        _matgateItems = [];
        _sessionOnMatgate.IsChecked = connection.SessionOnMatgate;
        ApplyGateway();
        _notes.Text = connection.Notes;
        _tags.Text = connection.Tags;

        var protocolName = Protocols.NameOf(connection.Protocol);
        _layout.SetHead(new KindSign(connection.Protocol, 52), _existing?.Name ?? T("Neue Verbindung", "New connection"),
            _existing is null ? T("Remote Desktop, VNC, SSH, Dateien, Website, Datenbank oder Desk (Fernwartung)", "Remote Desktop, VNC, SSH, files, website, database or Desk (remote support)") : $"{protocolName} · {Protocols.Address(connection)}");
        _layout.Delete.IsVisible = _existing is not null;
        _layout.Save.IsEnabled = _layout.Delete.IsEnabled = !locked;
        ApplyProtocol();
        if (locked)
        {
            _layout.Message.Show(ListLayout<RemoteConnection>.LockedNote(T("Verbindungen", "connections")), InfoSeverity.Info);
        }
    }

    /// <summary>Asks, then deletes a connection; false when the user said no or it failed.</summary>
    public static async Task<bool> DeleteAsync(Control owner, RemoteConnection connection, Action<string, InfoSeverity> show)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Verbindung löschen?", "Delete connection?"),
                F("„{0}“ wird gelöscht – auf allen Geräten, die mit der MatCloud abgleichen.", "“{0}” will be deleted – on every device that syncs with MatCloud.", connection.Name), T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        try
        {
            LibraryService.DeleteConnection(connection.Id);
            show(F("„{0}“ wurde gelöscht.", "“{0}” was deleted.", connection.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    /// <summary>Hide what does not apply: domain and display options only where the protocol has them, the key file only for SSH.</summary>
    // "Verbindung in Matgate": the connections of the chosen Matgate with this protocol (from the copy of its library).
    private void ApplyGateway()
    {
        var viaIndex = _via.SelectedIndex;
        var account = viaIndex > 0 && viaIndex <= _accounts.Count ? _accounts[viaIndex - 1] : null;
        _matgateField.IsVisible = account is not null;
        if (_matgateConnection.SelectedIndex >= 0 && _matgateConnection.SelectedIndex < _matgateItems.Count)
        {
            _matgateKeep = _matgateItems[_matgateConnection.SelectedIndex].Id;
        }

        var protocol = (ConnectionProtocol)Math.Max(0, _protocol.SelectedIndex);
        var library = account is { IsSignedIn: true } ? MatgateService.Library(account.Id) : null;
        _matgateItems = [.. (library?.Connections ?? []).Where(item => item.ProtocolKind == protocol)];
        _matgateConnection.ItemsSource = _matgateItems.Select(item =>
            $"{item.Name} · {item.Host}{(item.Port > 0 ? ":" + item.Port.ToString(CultureInfo.InvariantCulture) : "")}{(item.Folder.Length > 0 ? " (" + item.Folder.Replace("/", " › ") + ")" : "")}").ToList();
        _matgateConnection.SelectedIndex = _matgateKeep is { } keep ? _matgateItems.ToList().FindIndex(item => item.Id == keep) : -1;
        _matgateConnection.PlaceholderText = account is null ? ""
            : !account.IsSignedIn ? T("Erst bei diesem MatGate-Server anmelden (MatGate-Server › Anmelden)", "Sign in to this MatGate server first (MatGate servers › Sign in)")
            : library is null ? T("Die Verbindungen dieses MatGate-Servers sind noch nicht gelesen", "The connections of this MatGate server have not been read yet")
            : _matgateItems.Count == 0 ? T("Keine Verbindung dieses Protokolls auf dem MatGate-Server", "No connection with this protocol on the MatGate server")
            : T("Bitte wählen", "Please choose");
        _sessionOnMatgateRow.IsVisible = account is not null && protocol.IsScreen();
        ApplyWatchOnly();
    }

    // A Matgate connection the user may only watch opens as a session on Matgate only.
    private void ApplyWatchOnly()
    {
        var index = _matgateConnection.SelectedIndex;
        var watchOnly = index >= 0 && index < _matgateItems.Count && _matgateItems[index].IsWatchOnly;
        if (watchOnly)
        {
            _sessionOnMatgate.IsChecked = true;
        }

        _sessionOnMatgate.IsEnabled = !watchOnly;
    }

    private void ApplyProtocol()
    {
        var protocol = (ConnectionProtocol)Math.Max(0, _protocol.SelectedIndex);
        _layout.Sign = new KindSign(protocol, 52);
        var usesCredential = _credential.SelectedIndex > 0;
        // A new connection: a remote desktop answers with a certificate of its own, everything else is checked - until the person sets the switch.
        if (_existing is null && !_certificateChosen)
        {
            _settingCertificate = true;
            _ignoreCertificate.IsChecked = protocol == ConnectionProtocol.Rdp;
            _settingCertificate = false;
        }

        _port.Watermark = F("Standard: {0}", "Default: {0}", RemoteConnection.DefaultPort(protocol));
        var kind = protocol.KindOf();
        _userField.IsVisible = !usesCredential;
        _domainField.IsVisible = protocol.HasDomain() && !usesCredential;
        _keyField.IsVisible = protocol.HasKeyFile();
        _keyTextField.IsVisible = protocol.HasKeyFile();
        var desk = protocol.IsDesk();
        _displayTab.IsVisible = kind == ConnectionKind.Screen && !desk;
        _signInTab.IsVisible = _gatewayTab.IsVisible = !desk;
        _storage.Field.IsVisible = _storage.HasChoice && !desk; // a MatGate server keeps no Desk connections
        _deskIdField.IsVisible = _deskAccountField.IsVisible = _deskModeField.IsVisible = desk;
        _keyboardRow.IsVisible = _certificateRow.IsVisible = _monitorRow.IsVisible = _driveRow.IsVisible = _soundRow.IsVisible = protocol == ConnectionProtocol.Rdp;
        _addressRow.IsVisible = kind != ConnectionKind.Web && !desk;
        _urlField.IsVisible = kind == ConnectionKind.Web;
        _rootField.IsVisible = kind == ConnectionKind.Files;
        _databaseField.IsVisible = kind == ConnectionKind.Database;
        _generalCertificateRow.IsVisible = protocol.HasCertificate() && protocol != ConnectionProtocol.Rdp;
        ApplyGateway();
        if (_layout.Tabs.SelectedItem is TabItem { IsVisible: false })
        {
            _layout.Tabs.SelectedIndex = 0;
        }
    }

    private RemoteConnection Collect()
    {
        var portText = (_port.Text ?? "").Trim();
        int port;
        if (portText.Length == 0)
        {
            port = 0;
        }
        else if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port))
        {
            throw new BusinessException(T("Der Port ist eine Zahl zwischen 1 und 65535 (leer: Standard).", "The port is a number between 1 and 65535 (empty: default)."), nameof(RemoteConnection.Port));
        }

        var credentialIndex = _credential.SelectedIndex;
        var viaIndex = _via.SelectedIndex;
        var folderIndex = _folder.SelectedIndex;
        var protocol = (ConnectionProtocol)Math.Max(0, _protocol.SelectedIndex);
        var deskIndex = _deskAccount.SelectedIndex;
        return (_existing ?? new RemoteConnection()) with
        {
            Name = _name.Text ?? "",
            Protocol = protocol,
            Host = (protocol.IsDesk() ? _deskId.Text : _host.Text) ?? "",
            // No account chosen: a connection that came from another computer keeps the account it names (the business layer decides).
            DeskAccountId = !protocol.IsDesk() ? null : deskIndex >= 0 && deskIndex < _deskAccounts.Count ? _deskAccounts[deskIndex].Id : _existing?.DeskAccountId,
            DeskViewOnly = protocol.IsDesk() && _deskMode.SelectedIndex == 1,
            Port = port,
            FolderId = folderIndex > 0 && folderIndex <= _folders.Count ? _folders[folderIndex - 1].Id : null,
            IsFavorite = _favorite.IsChecked == true,
            CredentialId = credentialIndex > 0 && credentialIndex <= _credentials.Count ? _credentials[credentialIndex - 1].Id : null,
            UserName = credentialIndex > 0 ? "" : _user.Text ?? "",
            Domain = credentialIndex > 0 ? "" : _domain.Text ?? "",
            KeyFile = _keyFile.Text ?? "",
            Url = _url.Text ?? "",
            RootPath = _rootPath.Text ?? "",
            Database = _database.Text ?? "",
            Quality = (SessionQuality)Math.Max(0, _quality.SelectedIndex),
            Resolution = _resolution.Text ?? "auto",
            KeyboardLayout = KeyboardLayouts[Math.Max(0, _keyboard.SelectedIndex)].Id,
            IgnoreCertificate = _ignoreCertificate.IsChecked == true,
            Monitors = MonitorSetting(),
            PlaySound = _playSound.IsChecked == true,
            Drives = _driveMode.SelectedIndex switch { 1 => "*", 2 => _driveFolders.Text ?? "", _ => "" },
            Via = viaIndex > 0 ? ConnectVia.Matgate : ConnectVia.Direct,
            MatgateAccountId = viaIndex > 0 && viaIndex <= _accounts.Count ? _accounts[viaIndex - 1].Id : null,
            MatgateConnectionId = viaIndex > 0
                ? (_matgateConnection.SelectedIndex >= 0 && _matgateConnection.SelectedIndex < _matgateItems.Count ? _matgateItems[_matgateConnection.SelectedIndex].Id : _matgateKeep)
                : null,
            SessionOnMatgate = viaIndex > 0 && _sessionOnMatgate.IsChecked == true,
            Notes = _notes.Text ?? "",
            Tags = _tags.Text ?? "",
        };
    }

    /// <summary>The monitors of this computer as check boxes ("1: 2560 × 1440, Hauptmonitor"), the chosen ones ticked.</summary>
    private void LoadMonitors(string setting)
    {
        var chosen = SessionDisplay.Chosen(setting);
        var available = SessionDisplay.Ordered(SessionHub.AvailableMonitors());
        _monitorChecks.Clear();
        _monitorChoices.Children.Clear();
        var count = Math.Max(available.Count, chosen.Count == 0 ? 0 : chosen.Max());
        for (var number = 1; number <= count; number++)
        {
            var text = number <= available.Count
                ? $"Monitor {number}: {available[number - 1].Width} × {available[number - 1].Height}{(available[number - 1].Primary ? T(", Hauptmonitor", ", primary monitor") : "")}"
                : F("Monitor {0} (hier nicht angeschlossen)", "Monitor {0} (not connected here)", number);
            var check = new CheckBox { Content = text, IsChecked = chosen.Contains(number) };
            AutomationProperties.SetName(check, $"Monitor {number}");
            _monitorChecks.Add(check);
            _monitorChoices.Children.Add(check);
        }

        _monitorMode.SelectedIndex = setting switch
        {
            "" => 0,
            "one" => 1,
            "all" => 2,
            _ => 3,
        };
        _monitorChoices.IsVisible = _monitorMode.SelectedIndex == 3;
    }

    private string MonitorSetting() => _monitorMode.SelectedIndex switch
    {
        1 => "one",
        2 => "all",
        3 => string.Join(",", _monitorChecks.Select((check, index) => (check, number: index + 1)).Where(item => item.check.IsChecked == true).Select(item => item.number)),
        _ => "",
    };

    private async Task AddFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = T("Ordner für die Sitzung", "Folders for the session"), AllowMultiple = true });
        var paths = folders.Select(folder => folder.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0)
        {
            var current = (_driveFolders.Text ?? "").TrimEnd();
            _driveFolders.Text = string.Join("\n", new[] { current }.Where(text => text.Length > 0).Concat(paths));
        }
    }

    private RemoteConnection? TrySave()
    {
        RemoteConnection? saved = null;
        if (_layout.Run(() => saved = LibraryService.SaveConnection(Collect(), NewPrivateKey())))
        {
            if (_existing is { } before && before.Quality != saved!.Quality)
            {
                // Another quality chosen here counts, not the one a session was left in.
                UltraLow.Choose(saved.Id, false);
            }

            _existing = saved;
            _storage.Hide();
            var keyStored = SshKeys.IsStored(saved!.Id);
            _keyText.Text = "";
            _keyText.Watermark = keyStored ? T("Gespeichert – leer lassen, um ihn zu behalten", "Saved – leave empty to keep it") : _keyText.Watermark;
            _removeKey.IsChecked = false;
            _removeKey.IsVisible = keyStored;
        }

        return saved;
    }

    // The pasted key: null keeps the stored one, "" removes it.
    private string? NewPrivateKey()
    {
        if (_removeKey.IsChecked == true)
        {
            return "";
        }

        var text = _keyText.Text ?? "";
        return text.Trim().Length > 0 ? text : null;
    }

    private async Task BrowseKeyAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Privaten Schlüssel wählen", "Choose private key"), AllowMultiple = false });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            _keyFile.Text = path;
        }
    }

    private void Leave(string? message)
    {
        _existing = null;
        _newFolder = null;
        Closed?.Invoke(message);
    }
}
