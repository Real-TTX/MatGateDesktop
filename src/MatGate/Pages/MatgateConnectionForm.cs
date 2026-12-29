using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;
using MatGate.Sessions;

namespace MatGate.Pages;

/// <summary>
/// Create / update a connection IN a Matgate (Matgate's app API writes it back; Matgate decides who may). Tabs: Allgemein (a new one: where it is
/// kept; name, protocol, address, port, folder, own or shared) | Anmeldung (user, domain for RDP, password and - SSH, SFTP - private key: from Matgate 0.103
/// on, only sent, never kept or shown here; with credentials of the server only their name) | Anzeige (RDP: keyboard, certificate) | Notizen. A form of an
/// existing one opens at once with the library copy (an agent: name, folder, notes - its address only when the server calls it) and reads the library again behind it. A save belongs to the connection it was started for: the form may
/// show another one, or none, when Matgate answers - then the main window tells how it went (<see cref="Reported"/>). Buttons: Speichern, Verbinden, Zurück … Löschen (with
/// "Verwalten" in Matgate).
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
    private readonly TextBox _password = new() { PasswordChar = '●', RevealPassword = false, IsUndoEnabled = false };
    private readonly CheckBox _removePassword = new() { Content = T("Gespeichertes Passwort entfernen", "Remove the saved password") };
    private readonly TextBox _keyText = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 110, MaxHeight = 220, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), FontSize = 12, IsUndoEnabled = false };
    private readonly CheckBox _removeKey = new() { Content = T("Gespeicherten Schlüssel entfernen", "Remove the saved key") };
    private readonly MatDesktop.MatFormField _passwordField;
    private readonly MatDesktop.MatFormField _keyField;
    private readonly TextBlock _credentialName = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Control _credentialRow;
    private readonly Control _passwordNoteRow;
    private readonly StorageChoice _storage = new();
    private readonly Button _chooseFolder = Ui.Button("folder-open", T("Wählen", "Choose"));
    private readonly Button _connect = Ui.Button("play", T("Verbinden", "Connect"));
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
    private readonly MatDesktop.MatFormField _protocolField;
    private readonly TabItem _signInTab;
    private readonly Control _addressRow;
    private readonly Control _sharedRow;
    private bool _wantsShared;
    private readonly MatDesktop.MatFormField _domainField;
    private readonly TabItem _displayTab;
    private Guid _accountId;
    private MatgateConnectionItem? _existing;
    private string _keptLayout = "de-de-qwertz";
    private string _loaded = "";
    private int _load;

    public MatgateConnectionForm()
    {
        var fields = _layout.Fields;
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_host, T("Adresse", "Address"));
        _protocol.SelectionChanged += (_, _) => ApplyProtocol();
        _ignoreCertificate.IsCheckedChanged += (_, _) => _certificateChosen |= !_settingCertificate;
        AutomationProperties.SetName(_password, T("Passwort", "Password"));
        AutomationProperties.SetName(_keyText, T("SSH-Schlüssel", "SSH key"));
        _chooseFolder.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        AutomationProperties.SetName(_chooseFolder, T("Ordner wählen", "Choose folder"));
        _removePassword.IsCheckedChanged += (_, _) => _password.IsEnabled = _removePassword.IsChecked != true;
        _removeKey.IsCheckedChanged += (_, _) => _keyText.IsEnabled = _removeKey.IsChecked != true;
        _storage.Chosen = place =>
        {
            if (place is { } account)
            {
                UseAccount(account);
            }
            else
            {
                KeepHere?.Invoke();
            }
        };

        var general = _layout.AddTab(T("Allgemein", "General"));
        var signIn = _signInTab = _layout.AddTab(T("Anmeldung", "Sign-in"));
        _displayTab = _layout.AddTab(T("Anzeige", "Display"));
        var notes = _layout.AddTab(T("Notizen", "Notes"));

        _sharedRow = FormFields.SwitchRow(T("Mit anderen teilen", "Share with others"),
            T("An: Die Verwalter des Servers können sie für andere freigeben.", "On: the server’s administrators can share it with others."), _shared, isLast: true);
        _urlField = fields.Add(nameof(MatgateConnectionDraft.Url), T("Adresse der Website", "Website address"), _url, T("Ohne http(s):// nimmt der MatGate-Server https.", "Without http(s):// the MatGate server uses https."), general);
        _rootField = fields.Add(nameof(MatgateConnectionDraft.RootPath), T("Startordner", "Start folder"), _rootPath, T("SMB: Freigabe/Ordner; leer: ganz oben.", "SMB: share/folder; empty: the very top."), general);
        _databaseField = fields.Add(nameof(MatgateConnectionDraft.Database), T("Datenbank", "Database"), _database, tab: general);
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _storage.Field,
            fields.Add(nameof(MatgateConnectionDraft.Name), "Name", _name, T("So erscheint die Verbindung auf dem MatGate-Server und hier.", "This is how the connection appears on the MatGate server and here."), general),
            _protocolField = fields.Add(nameof(MatgateConnectionDraft.Protocol), T("Protokoll", "Protocol"), _protocol, tab: general),
            _addressRow = FormFields.AddressAndPort(
                fields.Add(nameof(MatgateConnectionDraft.Host), T("Adresse", "Address"), _host, T("Wie der MatGate-Server das Ziel erreicht", "How the MatGate server reaches the target"), general),
                fields.Add(nameof(MatgateConnectionDraft.Port), "Port", _port, T("Leer: Standard", "Empty: default"), general)),
            _urlField,
            _rootField,
            _databaseField,
            fields.Add(nameof(MatgateConnectionDraft.Folder), T("Ordner auf dem MatGate-Server", "Folder on the MatGate server"), new DockPanel { Children = { Ui.Docked(_chooseFolder, Dock.Right), _folder } }, T("Unterordner mit „/“; leer: keiner.", "Subfolders with “/”; empty: none."), general),
            _sharedRow,
        ]);
        _domainField = fields.Add(nameof(MatgateConnectionDraft.Domain), T("Domäne", "Domain"), _domain, T("Leer bei lokalen Konten; sonst z. B. FIRMA.", "Empty for local accounts; otherwise e.g. COMPANY."), signIn);
        _credentialRow = FormFields.Row(T("Zugangsdaten", "Credentials"), T("Benutzer und Passwort kommen vom Server.", "User and password come from the server."), _credentialName, isLast: true);
        _credentialRow.Margin = new Avalonia.Thickness(0, 0, 0, 14);
        _passwordNoteRow = FormFields.Row(T("Passwort", "Password"), null, _passwordNote, isLast: true);
        _passwordField = fields.Add(nameof(MatgateConnectionDraft.Password), T("Passwort", "Password"), new StackPanel { Spacing = 8, Children = { _password, _removePassword } },
            T("Liegt nur auf dem MatGate-Server.", "Is kept on the MatGate server only."), signIn);
        _keyField = fields.Add(nameof(MatgateConnectionDraft.PrivateKey), T("SSH-Schlüssel", "SSH key"), new StackPanel { Spacing = 8, Children = { _keyText, _removeKey } },
            T("Den privaten Schlüssel hier einfügen; das Passwort ist dann seine Passphrase.", "Paste the private key here; the password is then its passphrase."), signIn);
        EditLayout.ColumnOf(signIn).Children.AddRange(
        [
            _credentialRow,
            fields.Add(nameof(MatgateConnectionDraft.UserName), T("Benutzername", "User name"), _user, tab: signIn),
            _domainField,
            _passwordField,
            _keyField,
            _passwordNoteRow,
        ]);
        EditLayout.ColumnOf(_displayTab).Children.AddRange(
        [
            FormFields.Row(T("Tastatur", "Keyboard"), T("Das Tastaturlayout, das der Server für diese Sitzung annimmt.", "The keyboard layout the server assumes for this session."), _keyboard),
            FormFields.SwitchRow(T("Zertifikat nicht prüfen", "Do not check the certificate"), T("Die meisten Server haben ein selbst ausgestelltes Zertifikat.", "Most servers have a self-signed certificate."), _ignoreCertificate, isLast: true),
        ]);
        EditLayout.ColumnOf(notes).Children.Add(fields.Add(nameof(MatgateConnectionDraft.Notes), T("Notiz", "Note"), _notes, tab: notes));

        _layout.Extra.Children.Add(_connect);
        _layout.Save.Click += async (_, _) =>
        {
            var opened = _layout.Opened;
            if (await SaveAsync() is { } saved)
            {
                LeaveOrReport(opened, SavedText(saved));
            }
        };
        _connect.Click += async (_, _) => await ConnectAsync();
        _chooseFolder.Click += (_, _) => ChooseFolder();
        _layout.Back.Click += (_, _) => Leave(null);
        _layout.Delete.Click += async (_, _) =>
        {
            var opened = _layout.Opened;
            if (_existing is { } item && await DeleteAsync(this, _accountId, item, _layout.Message.Show, action => _layout.RunAsync(action, problem => ReportFailure(opened, problem,
                    F("„{0}“ wurde nicht gelöscht", "“{0}” was not deleted", item.Name)))))
            {
                LeaveOrReport(opened, F("„{0}“ wurde auf dem MatGate-Server gelöscht.", "“{0}” was deleted on the MatGate server.", item.Name));
            }
        };
        Content = _layout;
    }

    /// <summary>Called when the form is left (the message for the page it was opened from, null: nothing to say).</summary>
    public Action<string?>? Closed { get; set; }

    /// <summary>A save or delete was answered after the form went on to another connection or was left: what came of it, for the page shown now.</summary>
    public Action<string, InfoSeverity>? Reported { get; set; }

    /// <summary>"Dieser Computer" was chosen for a new connection: the main window shows the own form with what was typed.</summary>
    public Action? KeepHere { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public TextBox HostBox => _host;

    public TextBox UserBox => _user;

    public TextBox FolderBox => _folder;

    public TextBox PasswordBox => _password;

    public CheckBox RemovePasswordBox => _removePassword;

    public TextBox KeyBox => _keyText;

    public MatDesktop.MatFormField PasswordField => _passwordField;

    public MatDesktop.MatFormField KeyField => _keyField;

    /// <summary>The name of the server's credentials the connection uses.</summary>
    public Control CredentialRow => _credentialRow;

    /// <summary>What a server that takes no password from here says about it.</summary>
    public Control PasswordNoteRow => _passwordNoteRow;

    public ComboBox ProtocolChoice => _protocol;

    public Control SharedRow => _sharedRow;

    public MatDesktop.MatFormField ProtocolField => _protocolField;

    /// <summary>Address and port (not of an agent that connects to the server itself).</summary>
    public Control AddressRow => _addressRow;

    /// <summary>The tab with user and password (an agent has none: its setup made its password).</summary>
    public TabItem SignInTab => _signInTab;

    public StorageChoice Storage => _storage;

    /// <summary>Shows a connection of the account's Matgate (null: a new one, in <paramref name="folder"/>). An existing one is read again meanwhile.</summary>
    public void Load(Guid accountId, Guid? matgateConnectionId, string folder = "")
    {
        _layout.Reset();
        var item = matgateConnectionId is { } id ? MatgateService.FindConnection(accountId, id) : null;
        Show(accountId, item, item is null
            ? new MatgateConnectionDraft { Folder = folder }
            : MatgateConnectionDraft.Of(item));
        if (item is not null)
        {
            _ = ReadAgainAsync(_load, item);
        }
    }

    /// <summary>"Duplizieren": a new connection filled in like <paramref name="item"/>, saved only with "Speichern".</summary>
    public void LoadCopy(Guid accountId, MatgateConnectionItem item)
    {
        _layout.Reset();
        Show(accountId, null, MatgateService.CopyOf(item));
        if (item.HasStoredLogin || item.UsesCredential)
        {
            _layout.Message.Show(T("Die gespeicherte Anmeldung wird nicht mitkopiert.", "The saved sign-in is not copied."), InfoSeverity.Info);
        }
    }

    /// <summary>What was typed for a new connection, for the own form.</summary>
    public ConnectionEntry Typed() => new()
    {
        Name = _name.Text ?? "",
        Protocol = Protocol,
        Host = _host.Text ?? "",
        Port = _port.Text ?? "",
        Folder = _folder.Text ?? "",
        UserName = _user.Text ?? "",
        Domain = _domain.Text ?? "",
        PrivateKey = _keyText.Text ?? "",
        Url = _url.Text ?? "",
        RootPath = _rootPath.Text ?? "",
        Database = _database.Text ?? "",
        Notes = _notes.Text ?? "",
        KeyboardLayout = MatgateService.KeyboardLayoutId(ChosenLayout),
        IgnoreCertificate = _certificateChosen ? _ignoreCertificate.IsChecked : null,
    };

    /// <summary>Takes over what was typed in the own form; the rest stays as it is here.</summary>
    public void Take(ConnectionEntry entry)
    {
        _name.Text = entry.Name;
        _protocol.SelectedIndex = (int)entry.Protocol;
        _host.Text = entry.Host;
        _port.Text = entry.Port;
        _folder.Text = entry.Folder.Length > 0 ? entry.Folder : _folder.Text;
        _user.Text = entry.UserName;
        _domain.Text = entry.Domain;
        _keyText.Text = entry.PrivateKey;
        _url.Text = entry.Url;
        _rootPath.Text = entry.RootPath;
        _database.Text = entry.Database;
        _notes.Text = entry.Notes;
        if (MatgateService.KeyboardLayoutId(ChosenLayout) != entry.KeyboardLayout
            && KeyboardLayouts.ToList().FindIndex(layout => MatgateService.KeyboardLayoutId(layout.Id) == entry.KeyboardLayout) is >= 0 and var index)
        {
            _keyboard.SelectedIndex = index;
        }

        if (entry.IgnoreCertificate is { } ignore)
        {
            _ignoreCertificate.IsChecked = ignore;
            _certificateChosen = true;
        }
    }

    /// <summary>Another server for the new connection: what was typed stays.</summary>
    public void UseAccount(Guid accountId)
    {
        _accountId = accountId;
        ApplyAccount();
        ApplyProtocol();
    }

    /// <summary>Password and key leave the boxes (the form was left).</summary>
    public void ForgetSecrets()
    {
        _password.Text = "";
        _keyText.Text = "";
        _removePassword.IsChecked = false;
        _removeKey.IsChecked = false;
    }

    /// <summary>Asks, then deletes a connection on the server; false when the person said no or it failed.</summary>
    public static async Task<bool> DeleteAsync(Control owner, Guid accountId, MatgateConnectionItem item, Action<string, InfoSeverity> show, Func<Func<Task>, Task<bool>>? run = null)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Auf dem MatGate-Server löschen?", "Delete on the MatGate server?"),
                F("„{0}“ wird auf dem MatGate-Server gelöscht – für alle, die sie dort nutzen. Eigene Verbindungen, die darüber verbinden, gehen dann nicht mehr.", "“{0}” will be deleted on the MatGate server – for everyone who uses it there. Your own connections that connect through it will then stop working.", item.Name),
                T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        if (run is not null)
        {
            return await run(() => MatgateService.DeleteConnectionAsync(accountId, item.Id));
        }

        try
        {
            await MatgateService.DeleteConnectionAsync(accountId, item.Id);
            show(F("„{0}“ wurde auf dem MatGate-Server gelöscht.", "“{0}” was deleted on the MatGate server.", item.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    private void Show(Guid accountId, MatgateConnectionItem? item, MatgateConnectionDraft draft)
    {
        _load++;
        _accountId = accountId;
        _existing = item;
        ForgetSecrets();
        _name.Text = draft.Name;
        _protocol.SelectedIndex = (int)draft.Protocol;
        _protocol.IsEnabled = _existing is null;
        _host.Text = draft.Host;
        _port.Text = draft.Port > 0 && draft.Port != RemoteConnection.DefaultPort(draft.Protocol) ? draft.Port.ToString(CultureInfo.InvariantCulture) : "";
        _folder.Text = draft.Folder;
        _shared.IsChecked = _wantsShared = draft.Shared;
        _user.Text = draft.UserName;
        _domain.Text = draft.Domain;
        _keptLayout = draft.KeyboardLayout;
        _keyboard.SelectedIndex = KeyboardLayouts.ToList().FindIndex(layout => layout.Id == draft.KeyboardLayout);
        _ignoreCertificate.IsChecked = draft.IgnoreCertificate;
        _certificateChosen = _existing is null && draft.Name.Length > 0; // a copy keeps the switch of its original
        _notes.Text = draft.Notes;
        _url.Text = draft.Url;
        _rootPath.Text = draft.RootPath;
        _database.Text = draft.Database;
        _password.Watermark = _existing?.HasPassword == true ? T("gespeichert – leer lassen, um es zu behalten", "saved – leave empty to keep it")
            : _existing?.HasPrivateKey == true ? T("nicht gespeichert", "not saved") : T("nicht gespeichert – fragt beim Verbinden", "not saved – asks when connecting");
        _removePassword.IsVisible = _existing?.HasPassword == true;
        _keyText.Watermark = _existing?.HasPrivateKey == true ? T("Gespeichert – leer lassen, um ihn zu behalten", "Saved – leave empty to keep it") : "-----BEGIN OPENSSH PRIVATE KEY----- …";
        _removeKey.IsVisible = _existing?.HasPrivateKey == true;
        _credentialName.Text = _existing?.CredentialName ?? "";
        _passwordNote.Text = _existing?.HasStoredLogin == true
            ? T("Das Passwort liegt auf dem MatGate-Server und lässt sich nur dort ändern.", "The password is on the MatGate server and can only be changed there.")
            : T("Ein Passwort speicherst du auf dem Server; sonst fragt die Sitzung danach.", "Save a password on the server; otherwise the session asks for it.");
        ApplyAccount();
        ApplyProtocol();
        _loaded = Fields();
    }

    // What depends on the server: who may what there, whether it takes a password, the head.
    private void ApplyAccount()
    {
        var user = MatgateService.Library(_accountId)?.User;
        var account = MatgateService.Find(_accountId);

        // Own or shared: only when there is a choice, only for a new one. A server without the choice does not change what the person wants on the others.
        if (_sharedRow.IsVisible)
        {
            _wantsShared = _shared.IsChecked == true;
        }

        _sharedRow.IsVisible = _existing is null && user is { CanCreatePrivate: true, CanCreateShared: true };
        if (_existing is null)
        {
            _shared.IsChecked = _sharedRow.IsVisible ? _wantsShared : user?.CanCreatePrivate != true;
        }

        if (_existing is null)
        {
            _storage.Show(MatgateService.AccountsForNew(), _accountId);
        }
        else
        {
            _storage.Hide();
        }

        var locked = AccessPolicy.IsConfigurationLocked;
        var canEdit = _existing is { } item ? MatgateService.CanEdit(item) : MatgateService.CanCreate(_accountId);
        _layout.SetHead(new KindSign(Protocol, 52), _existing?.Name ?? T("Neue Verbindung auf dem MatGate-Server", "New connection on the MatGate server"),
            Protocol.IsAgent() ? F("MatGate Agent · in „{0}“", "MatGate Agent · in “{0}”", account?.Name)
                : _existing is { } shown && shown.ProtocolKind is { } kind ? F("{0} · {1} · in „{2}“", "{0} · {1} · in “{2}”", Protocols.NameOf(kind), shown.Host, account?.Name) : F("In „{0}“", "In “{0}”", account?.Name));
        _layout.Delete.IsVisible = _existing?.CanDelete == true;
        _layout.Save.IsEnabled = canEdit;
        _connect.IsEnabled = canEdit;
        _layout.Delete.IsEnabled = !locked;
        _layout.Back.IsEnabled = true;
        _chooseFolder.IsVisible = MatgateService.FolderPaths(_accountId).Count > 0;

        var usesCredential = _existing?.UsesCredential == true;
        _credentialRow.IsVisible = usesCredential;
        _user.IsEnabled = _domain.IsEnabled = !usesCredential;
        var takesLogin = MatgateService.TakesLogin(_accountId);
        _passwordField.IsVisible = takesLogin && !usesCredential && !Protocol.IsAgent();
        _passwordNoteRow.IsVisible = !takesLogin && !usesCredential;
        if (locked)
        {
            _layout.Message.Show(ListLayout<MatgateConnectionItem>.LockedNote(T("Verbindungen", "connections")), InfoSeverity.Info);
        }
        else if (_existing is { CanEdit: false })
        {
            _layout.Message.Show(T("Diese Verbindung darfst du auf dem MatGate-Server nicht bearbeiten.", "You may not edit this connection on the MatGate server."), InfoSeverity.Info);
        }
    }

    // The library again behind the open form: somebody may have changed the connection. Shown only while nothing was typed - only changed fields are
    // sent anyway. Not reachable: the copy will do.
    private async Task ReadAgainAsync(int load, MatgateConnectionItem item)
    {
        string? problem = null;
        try
        {
            await MatgateService.RefreshLibraryAsync(_accountId);
        }
        catch (BusinessException exception)
        {
            problem = exception.Message;
        }

        if (load != _load)
        {
            return;
        }

        if (problem is not null)
        {
            if (MatgateService.Find(_accountId)?.IsSignedIn != true)
            {
                _layout.Message.Show(problem, InfoSeverity.Error);
            }

            return;
        }

        var now = MatgateService.FindConnection(_accountId, item.Id);
        if (now is null)
        {
            _layout.Message.Show(T("Diese Verbindung gibt es auf dem MatGate-Server nicht mehr.", "This connection no longer exists on the MatGate server."), InfoSeverity.Warning);
        }
        else if (Fields() == _loaded && !HasTypedSecret && (now != _existing || _passwordNoteRow.IsVisible == MatgateService.TakesLogin(_accountId)))
        {
            Show(_accountId, now, MatgateConnectionDraft.Of(now));
        }
    }

    private bool HasTypedSecret => _password.Text is { Length: > 0 } || _keyText.Text is { Length: > 0 } || _removePassword.IsChecked == true || _removeKey.IsChecked == true;

    // Every field as text - without password and key -, to tell whether something was typed.
    private string Fields() => string.Join('\u001f', _name.Text, _protocol.SelectedIndex, _host.Text, _port.Text, _folder.Text, _shared.IsChecked, _user.Text, _domain.Text,
        _keyboard.SelectedIndex, _ignoreCertificate.IsChecked, _notes.Text, _url.Text, _rootPath.Text, _database.Text);

    private string ChosenLayout => _keyboard.SelectedIndex is >= 0 and var index && index < KeyboardLayouts.Count ? KeyboardLayouts[index].Id : _keptLayout;

    private async Task<MatgateConnectionItem?> SaveAsync()
    {
        MatgateConnectionItem? saved = null;
        var opened = _layout.Opened;
        var name = _existing?.Name ?? (_name.Text ?? "").Trim();
        var canConnect = _connect.IsEnabled;
        _connect.IsEnabled = false;
        var ok = await _layout.RunAsync(async () => saved = await MatgateService.SaveConnectionAsync(_accountId, _existing?.Id, Collect(), _existing),
            problem => ReportFailure(opened, problem, F("„{0}“ wurde nicht gespeichert", "“{0}” was not saved", name)));
        if (opened == _layout.Opened)
        {
            _connect.IsEnabled = canConnect;
        }

        return ok ? saved : null;
    }

    private static string SavedText(MatgateConnectionItem saved) => F("„{0}“ wurde auf dem MatGate-Server gespeichert.", "“{0}” was saved on the MatGate server.", saved.Name);

    // The form still shows the connection the request was for: it closes. Else what it shows now is somebody else's.
    private void LeaveOrReport(int opened, string message)
    {
        if (opened == _layout.Opened)
        {
            Leave(message);
        }
        else
        {
            Reported?.Invoke(message, InfoSeverity.Success);
        }
    }

    // An error the person cannot see in this form (another connection in it, or another page shown): with the name of the connection and the field.
    private void ReportFailure(int opened, BusinessException problem, string what)
    {
        if (opened == _layout.Opened && TopLevel.GetTopLevel(this) is not null)
        {
            return;
        }

        var field = problem.Field is { } name ? _layout.Fields.Find(name)?.Label : null;
        Reported?.Invoke(field is null ? $"{what}: {problem.Message}" : $"{what}: {field} – {problem.Message}", InfoSeverity.Error);
    }

    // "Verbinden" saves first, as in the own form, and opens the connection as it stands here - not a copy in the own library, which may have a login or
    // address of its own.
    private async Task ConnectAsync()
    {
        var accountId = _accountId;
        var opened = _layout.Opened;
        if (await SaveAsync() is not { } saved)
        {
            return;
        }

        if (opened != _layout.Opened)
        {
            // The person went on to another connection: that one stays, and no session comes over it.
            Reported?.Invoke(SavedText(saved), InfoSeverity.Success);
            return;
        }

        Show(accountId, saved, MatgateConnectionDraft.Of(saved));
        try
        {
            await SessionLauncher.OpenAsync(MatgateService.AsConnection(accountId, saved), Ui.WindowOf(this));
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
            ReportFailure(opened, exception, F("„{0}“ wurde nicht verbunden", "“{0}” was not connected", saved.Name));
        }
    }

    private void ChooseFolder()
    {
        var menu = new MenuFlyout();
        foreach (var path in MatgateService.FolderPaths(_accountId).Prepend(""))
        {
            var item = new MenuItem { Header = new TextBlock { Text = path.Length > 0 ? path.Replace("/", " › ") : T("Kein Ordner", "No folder") } };
            item.Click += (_, _) => _folder.Text = path;
            menu.Items.Add(item);
        }

        menu.ShowAt(_chooseFolder);
    }

    private void Leave(string? message)
    {
        ForgetSecrets();
        _load++;
        Closed?.Invoke(message);
    }

    // An agent is no choice here: its connection is made by "Agent installieren" or on the server, and stays one.
    private ConnectionProtocol Protocol => _existing?.ProtocolKind?.IsAgent() == true ? ConnectionProtocol.Agent : (ConnectionProtocol)Math.Max(0, _protocol.SelectedIndex);

    private void ApplyProtocol()
    {
        var protocol = Protocol;
        _protocolField.IsVisible = _signInTab.IsVisible = !protocol.IsAgent();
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
        _addressRow.IsVisible = kind != ConnectionKind.Web && (!protocol.IsAgent() || _existing?.Host.Length > 0); // most agents connect to the server themselves
        _urlField.IsVisible = kind == ConnectionKind.Web;
        _rootField.IsVisible = kind == ConnectionKind.Files;
        _databaseField.IsVisible = kind == ConnectionKind.Database;
        _keyField.IsVisible = _passwordField.IsVisible && protocol.HasKeyFile();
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

        return new MatgateConnectionDraft
        {
            Name = _name.Text ?? "",
            Protocol = Protocol,
            Host = _host.Text ?? "",
            Port = port,
            UserName = _user.Text ?? "",
            Domain = _domain.Text ?? "",
            Folder = _folder.Text ?? "",
            Notes = _notes.Text ?? "",
            KeyboardLayout = ChosenLayout,
            IgnoreCertificate = _ignoreCertificate.IsChecked == true,
            Url = _url.Text ?? "",
            RootPath = _rootPath.Text ?? "",
            Database = _database.Text ?? "",
            Shared = _shared.IsChecked == true,
            Password = _passwordField.IsVisible ? Secret(_password, _removePassword) : null,
            PrivateKey = _keyField.IsVisible ? Secret(_keyText, _removeKey) : null,
        };
    }

    // Null keeps what the server has, "" removes it.
    private static string? Secret(TextBox box, CheckBox remove) =>
        remove.IsChecked == true ? "" : box.Text is { Length: > 0 } text ? text : null;
}
