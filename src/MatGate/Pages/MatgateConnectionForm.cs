using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;

namespace MatGate.Pages;

/// <summary>
/// Create / update a connection IN a Matgate (Matgate's app API writes it back; Matgate decides who may). Tabs: Allgemein (name,
/// protocol, address, port, folder, own or shared) | Anmeldung (user, domain for RDP - the password is set in Matgate, never from here)
/// | Anzeige (RDP: keyboard, certificate) | Notizen. Buttons: Speichern, Zurück … Löschen (with "Verwalten" in Matgate).
/// </summary>
public sealed class MatgateConnectionForm : UserControl
{
    /// <summary>Matgate's keyboard layouts (its connection form) with their German names.</summary>
    public static IReadOnlyList<(string Id, string Name)> KeyboardLayouts =>
    [
        ("de-de-qwertz", T("Deutsch", "German")), ("de-ch-qwertz", T("Deutsch (Schweiz)", "German (Switzerland)")), ("en-us-qwerty", T("Englisch (USA)", "English (US)")),
        ("en-gb-qwerty", T("Englisch (Großbritannien)", "English (UK)")), ("fr-fr-azerty", T("Französisch", "French")), ("fr-be-azerty", T("Französisch (Belgien)", "French (Belgium)")),
        ("fr-ch-qwertz", T("Französisch (Schweiz)", "French (Switzerland)")), ("it-it-qwerty", T("Italienisch", "Italian")), ("es-es-qwerty", T("Spanisch", "Spanish")),
        ("es-latam-qwerty", T("Spanisch (Lateinamerika)", "Spanish (Latin America)")), ("pt-br-qwerty", T("Portugiesisch (Brasilien)", "Portuguese (Brazil)")), ("sv-se-qwerty", T("Schwedisch", "Swedish")),
        ("da-dk-qwerty", T("Dänisch", "Danish")), ("nb-no-qwerty", T("Norwegisch", "Norwegian")), ("hu-hu-qwertz", T("Ungarisch", "Hungarian")), ("tr-tr-qwerty", T("Türkisch", "Turkish")),
        ("ja-jp-qwerty", T("Japanisch", "Japanese")),
    ];

    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _protocol = new() { ItemsSource = Protocols.MatgateNames, MinWidth = 260 };
    private readonly TextBox _host = new() { Watermark = T("server.example.com oder 192.168.1.10", "server.example.com or 192.168.1.10") };
    private readonly TextBox _port = new() { Width = 140 };
    private readonly TextBox _folder = new() { Watermark = T("z. B. Kunden/Müller GmbH", "e.g. Customers/Miller Inc.") };
    private readonly ToggleSwitch _shared = new() { OnContent = "", OffContent = "" };
    private readonly TextBox _user = new();
    private readonly TextBox _domain = new();
    private readonly TextBlock _passwordNote = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _keyboard = new() { ItemsSource = KeyboardLayouts.Select(layout => layout.Name).ToList(), MinWidth = 260 };
    private readonly ToggleSwitch _ignoreCertificate = new() { OnContent = "", OffContent = "" };
    private bool _certificateChosen;
    private bool _settingCertificate;
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140 };
    private readonly TextBox _url = new() { Watermark = "https://intranet.example.com" };
    private readonly TextBox _rootPath = new() { Watermark = T("/home/anna oder freigabe/ordner", "/home/anna or share/folder") };
    private readonly TextBox _database = new() { Watermark = T("Leer: alle, die der Benutzer sehen darf", "Empty: all the user may see") };
    private readonly MatDesktop.MatFormField _urlField;
    private readonly MatDesktop.MatFormField _rootField;
    private readonly MatDesktop.MatFormField _databaseField;
    private readonly Control _addressRow;
    private readonly Control _sharedRow;
    private readonly MatDesktop.MatFormField _domainField;
    private readonly TabItem _displayTab;
    private Guid _accountId;
    private MatgateConnectionItem? _existing;
    private string _keptLayout = "de-de-qwertz";

    public MatgateConnectionForm()
    {
        var fields = _layout.Fields;
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_host, T("Adresse", "Address"));
        _protocol.SelectionChanged += (_, _) => ApplyProtocol();
        _ignoreCertificate.IsCheckedChanged += (_, _) => _certificateChosen |= !_settingCertificate;

        var general = _layout.AddTab(T("Allgemein", "General"));
        var signIn = _layout.AddTab(T("Anmeldung", "Sign-in"));
        _displayTab = _layout.AddTab(T("Anzeige", "Display"));
        var notes = _layout.AddTab(T("Notizen", "Notes"));

        _sharedRow = FormFields.SwitchRow(T("Mit anderen teilen", "Share with others"),
            T("Aus: deine eigene Verbindung auf dem MatGate-Server. An: eine gemeinsame, die die Verwalter des Servers anderen freigeben.", "Off: your own connection on the MatGate server. On: a shared one that the server’s administrators share with others."), _shared, isLast: true);
        _urlField = fields.Add(nameof(MatgateConnectionDraft.Url), T("Adresse der Website", "Website address"), _url, T("Ohne http(s):// nimmt der MatGate-Server https.", "Without http(s):// the MatGate server uses https."), general);
        _rootField = fields.Add(nameof(MatgateConnectionDraft.RootPath), T("Startordner", "Start folder"), _rootPath, T("SMB: Freigabe/Ordner; leer: ganz oben.", "SMB: share/folder; empty: the very top."), general);
        _databaseField = fields.Add(nameof(MatgateConnectionDraft.Database), T("Datenbank", "Database"), _database, tab: general);
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            fields.Add(nameof(MatgateConnectionDraft.Name), "Name", _name, T("So erscheint die Verbindung auf dem MatGate-Server und hier.", "This is how the connection appears on the MatGate server and here."), general),
            fields.Add(nameof(MatgateConnectionDraft.Protocol), T("Protokoll", "Protocol"), _protocol, tab: general),
            _addressRow = FormFields.AddressAndPort(
                fields.Add(nameof(MatgateConnectionDraft.Host), T("Adresse", "Address"), _host, T("Wie der MatGate-Server das Ziel erreicht", "How the MatGate server reaches the target"), general),
                fields.Add(nameof(MatgateConnectionDraft.Port), "Port", _port, T("Leer: Standard", "Empty: default"), general)),
            _urlField,
            _rootField,
            _databaseField,
            fields.Add(nameof(MatgateConnectionDraft.Folder), T("Ordner auf dem MatGate-Server", "Folder on the MatGate server"), _folder, T("Unterordner mit „/“; leer: keiner.", "Subfolders with “/”; empty: none."), general),
            _sharedRow,
        ]);
        _domainField = fields.Add(nameof(MatgateConnectionDraft.Domain), T("Domäne", "Domain"), _domain, T("Leer bei lokalen Konten; sonst z. B. FIRMA.", "Empty for local accounts; otherwise e.g. COMPANY."), signIn);
        EditLayout.ColumnOf(signIn).Children.AddRange(
        [
            fields.Add(nameof(MatgateConnectionDraft.UserName), T("Benutzername", "User name"), _user, tab: signIn),
            _domainField,
            FormFields.Row(T("Passwort", "Password"), null, _passwordNote, isLast: true),
        ]);
        EditLayout.ColumnOf(_displayTab).Children.AddRange(
        [
            FormFields.Row(T("Tastatur", "Keyboard"), T("Das Tastaturlayout, das der Server für diese Sitzung annimmt.", "The keyboard layout the server assumes for this session."), _keyboard),
            FormFields.SwitchRow(T("Zertifikat nicht prüfen", "Do not check the certificate"), T("Die meisten Server haben ein selbst ausgestelltes Zertifikat.", "Most servers have a self-signed certificate."), _ignoreCertificate, isLast: true),
        ]);
        EditLayout.ColumnOf(notes).Children.Add(fields.Add(nameof(MatgateConnectionDraft.Notes), T("Notiz", "Note"), _notes, tab: notes));

        _layout.Save.Click += async (_, _) =>
        {
            MatgateConnectionItem? saved = null;
            if (await _layout.RunAsync(async () => saved = await MatgateService.SaveConnectionAsync(_accountId, _existing?.Id, Collect())))
            {
                Closed?.Invoke(F("„{0}“ wurde auf dem MatGate-Server gespeichert.", "“{0}” was saved on the MatGate server.", saved!.Name));
            }
        };
        _layout.Back.Click += (_, _) => Closed?.Invoke(null);
        _layout.Delete.Click += async (_, _) =>
        {
            if (_existing is not { } item
                || !await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Auf dem MatGate-Server löschen?", "Delete on the MatGate server?"),
                    F("„{0}“ wird auf dem MatGate-Server gelöscht – für alle, die sie dort nutzen. Eigene Verbindungen, die darüber verbinden, gehen dann nicht mehr.", "“{0}” will be deleted on the MatGate server – for everyone who uses it there. Your own connections that connect through it will then stop working.", item.Name),
                    T("Löschen", "Delete"), isDestructive: true))
            {
                return;
            }

            if (await _layout.RunAsync(() => MatgateService.DeleteConnectionAsync(_accountId, item.Id)))
            {
                Closed?.Invoke(F("„{0}“ wurde auf dem MatGate-Server gelöscht.", "“{0}” was deleted on the MatGate server.", item.Name));
            }
        };
        Content = _layout;
    }

    /// <summary>Called when the form is left (the message for the Matgate page, null: nothing to say).</summary>
    public Action<string?>? Closed { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public TextBox HostBox => _host;

    public ComboBox ProtocolChoice => _protocol;

    public Control SharedRow => _sharedRow;

    /// <summary>Shows a connection of the account's Matgate (null: a new one).</summary>
    public void Load(Guid accountId, Guid? matgateConnectionId)
    {
        _layout.Reset();
        _accountId = accountId;
        var account = MatgateService.Find(accountId);
        var library = MatgateService.Library(accountId);
        _existing = matgateConnectionId is { } id ? library?.Connections.FirstOrDefault(item => item.Id == id) : null;
        var draft = _existing is { } item ? MatgateConnectionDraft.Of(item) : new MatgateConnectionDraft { Shared = library?.User.CanCreatePrivate != true };

        _name.Text = draft.Name;
        _protocol.SelectedIndex = (int)draft.Protocol;
        _protocol.IsEnabled = _existing is null;
        _host.Text = draft.Host;
        _port.Text = draft.Port > 0 && draft.Port != RemoteConnection.DefaultPort(draft.Protocol) ? draft.Port.ToString(CultureInfo.InvariantCulture) : "";
        _folder.Text = draft.Folder;
        _shared.IsChecked = draft.Shared;
        _user.Text = draft.UserName;
        _domain.Text = draft.Domain;
        _keptLayout = draft.KeyboardLayout;
        _keyboard.SelectedIndex = KeyboardLayouts.ToList().FindIndex(layout => layout.Id == draft.KeyboardLayout);
        _ignoreCertificate.IsChecked = draft.IgnoreCertificate;
        _certificateChosen = false;
        _notes.Text = draft.Notes;
        _url.Text = draft.Url;
        _rootPath.Text = draft.RootPath;
        _database.Text = draft.Database;
        _passwordNote.Text = _existing?.HasStoredLogin == true
            ? T("Der MatGate-Server hat ein Passwort für diese Verbindung gespeichert. Es bleibt dort – ändern nur auf dem Server.", "The MatGate server has stored a password for this connection. It stays there – change it only on the server.")
            : T("Diese App schickt dem MatGate-Server nie ein Passwort. Ein gespeichertes Passwort setzt du auf dem Server; sonst fragt die Sitzung danach.", "This app never sends a password to the MatGate server. You set a stored password on the server; otherwise the session asks for it.");

        // Own or shared: only when there is a choice, only for a new one.
        var user = library?.User;
        _sharedRow.IsVisible = _existing is null && user is { CanCreatePrivate: true, CanCreateShared: true };
        var protocolName = Protocols.NameOf(draft.Protocol);
        _layout.SetHead(new KindSign(draft.Protocol, 52), _existing?.Name ?? T("Neue Verbindung auf dem MatGate-Server", "New connection on the MatGate server"),
            _existing is null ? F("In „{0}“", "In “{0}”", account?.Name) : F("{0} · {1} · in „{2}“", "{0} · {1} · in “{2}”", protocolName, draft.Host, account?.Name));
        _layout.Delete.IsVisible = _existing?.CanDelete == true;
        _layout.Save.IsEnabled = _existing?.CanEdit ?? user?.CanCreate == true;
        _layout.Delete.IsEnabled = true;
        _layout.Back.IsEnabled = true;
        if (_existing is { CanEdit: false })
        {
            _layout.Message.Show(T("Diese Verbindung darfst du auf dem MatGate-Server nicht bearbeiten.", "You may not edit this connection on the MatGate server."), InfoSeverity.Info);
        }

        ApplyProtocol();
    }

    private void ApplyProtocol()
    {
        var protocol = (ConnectionProtocol)Math.Max(0, _protocol.SelectedIndex);
        _layout.Sign = new KindSign(protocol, 52);
        // A new connection: a remote desktop answers with a certificate of its own, everything else is checked - until the person sets the switch.
        if (_existing is null && !_certificateChosen)
        {
            _settingCertificate = true;
            _ignoreCertificate.IsChecked = protocol == ConnectionProtocol.Rdp;
            _settingCertificate = false;
        }

        _port.Watermark = F("Standard: {0}", "Default: {0}", RemoteConnection.DefaultPort(protocol));
        var kind = protocol.KindOf();
        _domainField.IsVisible = protocol.HasDomain();
        _displayTab.IsVisible = protocol.HasCertificate();
        _addressRow.IsVisible = kind != ConnectionKind.Web;
        _urlField.IsVisible = kind == ConnectionKind.Web;
        _rootField.IsVisible = kind == ConnectionKind.Files;
        _databaseField.IsVisible = kind == ConnectionKind.Database;
        if (_layout.Tabs.SelectedItem is TabItem { IsVisible: false })
        {
            _layout.Tabs.SelectedIndex = 0;
        }
    }

    private MatgateConnectionDraft Collect()
    {
        var portText = (_port.Text ?? "").Trim();
        int port;
        if (portText.Length == 0)
        {
            port = 0;
        }
        else if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
        {
            throw new BusinessException(T("Der Port ist eine Zahl zwischen 1 und 65535 (leer: Standard).", "The port is a number between 1 and 65535 (empty: default)."), nameof(MatgateConnectionDraft.Port));
        }

        var keyboard = _keyboard.SelectedIndex;
        return new MatgateConnectionDraft
        {
            Name = _name.Text ?? "",
            Protocol = (ConnectionProtocol)Math.Max(0, _protocol.SelectedIndex),
            Host = _host.Text ?? "",
            Port = port,
            UserName = _user.Text ?? "",
            Domain = _domain.Text ?? "",
            Folder = _folder.Text ?? "",
            Notes = _notes.Text ?? "",
            KeyboardLayout = keyboard >= 0 && keyboard < KeyboardLayouts.Count ? KeyboardLayouts[keyboard].Id : _keptLayout,
            IgnoreCertificate = _ignoreCertificate.IsChecked == true,
            Url = _url.Text ?? "",
            RootPath = _rootPath.Text ?? "",
            Database = _database.Text ?? "",
            Shared = _shared.IsChecked == true,
        };
    }
}
