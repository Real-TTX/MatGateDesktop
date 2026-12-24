using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;

namespace MatGate.Pages;

/// <summary>
/// "Zugangsdaten": the vault - saved credentials for many connections. Each row: name, user, whether a password is stored on THIS
/// computer and how many connections use it. Below: Neue Zugangsdaten, Bearbeiten … Löschen.
/// </summary>
public sealed class CredentialsPage : UserControl
{
    private readonly ListLayout<StoredCredential> _layout;
    private readonly ComboBox _filter;
    private readonly Button _new = Ui.Button("plus", T("Neue Zugangsdaten", "New credentials"), "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    public CredentialsPage()
    {
        _layout = new ListLayout<StoredCredential>(T("Zugangsdaten", "Credentials"),
            T("Benutzer und Passwort einmal speichern und in vielen Verbindungen verwenden. Passwörter liegen geschützt auf diesem Computer (Windows: DPAPI, macOS: Schlüsselbund) und gehen nie in die Cloud.",
                "Save user and password once and use them in many connections. Passwords stay protected on this computer (Windows: DPAPI, macOS: Keychain) and never go to the cloud."),
            T("Name, Benutzer oder Domäne suchen", "Search name, user or domain"), T("Zugangsdaten", "Credentials"), Row);
        _filter = _layout.Toolbar.AddChoice(T("Passwort", "Password"), [T("Alle", "All"), T("Mit Passwort auf diesem Computer", "With password on this computer"), T("Ohne Passwort", "Without password")], 260);
        _layout.Toolbar.Changed += (_, _) => Refresh();
        _layout.Actions.Children.AddRange([_new, _edit, _delete]);
        ActionBar.SetSeparated(_delete, true);
        _layout.SelectionChanged += (_, _) => ApplyButtons();
        _layout.ItemActivated += (_, credential) => Ui.MainOf(this)?.ShowCredentialForm(credential.Id);
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowCredentialForm(null);
        _edit.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } credential)
            {
                Ui.MainOf(this)?.ShowCredentialForm(credential.Id);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } credential)
            {
                await CredentialForm.DeleteAsync(this, credential, _layout.Message.Show);
            }
        };
        Content = _layout;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    public ListBox List => _layout.List;

    public void ShowMessage(string text, InfoSeverity severity) => _layout.Message.Show(text, severity);

    public void Refresh()
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        _layout.ShowPolicy(locked ? ListLayout<StoredCredential>.LockedNote(T("Zugangsdaten", "credentials"))
            : AccessPolicy.ArePasswordsDisabled ? T("Von deiner Organisation festgelegt: Passwörter werden nicht gespeichert, MatGate fragt bei jeder Verbindung (Richtlinie DisableSavedPasswords).", "Set by your organization: passwords are not saved, MatGate asks at every connection (DisableSavedPasswords policy).") : null);
        var all = CredentialService.List();
        var list = CredentialService.List(_layout.Toolbar.SearchText).Where(credential => _filter.SelectedIndex switch
        {
            1 => credential.HasPassword,
            2 => !credential.HasPassword,
            _ => true,
        }).ToList();
        var count = list.Count == all.Count ? (all.Count == 1 ? T("1 Eintrag", "1 entry") : F("{0} Einträge", "{0} entries", all.Count)) : F("{0} von {1} Einträgen", "{0} of {1} entries", list.Count, all.Count);
        var empty = all.Count == 0
            ? new EmptyState("key", T("Noch keine Zugangsdaten", "No credentials yet"), T("Speichere Benutzer und Passwort einmal und wähle sie in den Verbindungen.", "Save user and password once and choose them in the connections."), locked ? null : NewButton())
            : new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Keine Zugangsdaten passen zu Suche und Filter.", "No credentials match the search and filter."));
        _layout.Show(list, credential => credential.Id, count, empty);
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("Neue Zugangsdaten", "New credentials"), "MatButton.Primary");
        button.Click += (_, _) => Ui.MainOf(this)?.ShowCredentialForm(null);
        return button;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void ApplyButtons()
    {
        var credential = _layout.SelectedItem;
        var locked = AccessPolicy.IsConfigurationLocked;
        _new.IsEnabled = !locked;
        _edit.IsEnabled = credential is not null;
        _delete.IsEnabled = credential is not null && !locked;
    }

    private static Control Row(StoredCredential credential)
    {
        var used = CredentialService.UsageCount(credential.Id);
        var user = credential.Domain.Length > 0 ? $"{credential.Domain}\\{credential.UserName}" : credential.UserName;
        var text = new StackPanel
        {
            Margin = new Thickness(16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = credential.Name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = $"{user} · {(used == 1 ? T("1 Verbindung", "1 connection") : F("{0} Verbindungen", "{0} connections", used))}", TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
            },
        };
        var state = credential.HasPassword
            ? new StatePill(T("Passwort gespeichert", "Password saved"), "lock", Tone.Success)
            : new StatePill(T("Fragt beim Verbinden", "Asks when connecting"), "key", Tone.Muted);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 52 };
        row.Children.Add(Ui.IconTile("key", 44, 22));
        row.Children.Add(Ui.Cell(text, 0, 1));
        row.Children.Add(Ui.Cell(state, 0, 2));
        return row;
    }
}

/// <summary>
/// Create / update saved credentials. Tabs: Allgemein (name, user, domain, password) | Verwendung (the connections that use them) |
/// Notizen. The password box is empty: typing replaces the stored one, "Passwort entfernen" deletes it.
/// </summary>
public sealed class CredentialForm : UserControl
{
    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new();
    private readonly TextBox _user = new();
    private readonly TextBox _domain = new();
    private readonly TextBox _password = new() { PasswordChar = '●', RevealPassword = false };
    private readonly CheckBox _removePassword = new() { Content = T("Gespeichertes Passwort entfernen", "Remove the saved password") };
    private readonly TextBox _notes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140 };
    private readonly StackPanel _usage = new() { Spacing = 6 };
    private readonly MatFormField _passwordField;
    private StoredCredential? _existing;

    public CredentialForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_password, T("Passwort", "Password"));
        var general = _layout.AddTab(T("Allgemein", "General"));
        var usage = _layout.AddTab(T("Verwendung", "Usage"));
        var notes = _layout.AddTab(T("Notizen", "Notes"));
        _passwordField = _layout.Fields.Add("Password", T("Passwort", "Password"), new StackPanel { Spacing = 8, Children = { _password, _removePassword } },
            T("Bleibt geschützt auf diesem Computer und geht nie in die Cloud.", "Stays protected on this computer and never goes to the cloud."), general);
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _layout.Fields.Add(nameof(StoredCredential.Name), "Name", _name, T("z. B. „Domänen-Admin Büro“", "e.g. “Domain admin office”"), general),
            FormFields.Pair(
                _layout.Fields.Add(nameof(StoredCredential.UserName), T("Benutzername", "User name"), _user, tab: general),
                _layout.Fields.Add(nameof(StoredCredential.Domain), T("Domäne", "Domain"), _domain, T("Nur für Remote Desktop, sonst leer", "Only for Remote Desktop, otherwise empty"), general)),
            _passwordField,
        ]);
        EditLayout.ColumnOf(usage).Children.Add(_usage);
        EditLayout.ColumnOf(notes).Children.Add(_layout.Fields.Add(nameof(StoredCredential.Notes), T("Notiz", "Note"), _notes, tab: notes));

        _layout.Save.Click += (_, _) =>
        {
            StoredCredential? saved = null;
            var typed = _password.Text ?? "";
            string? newPassword = _removePassword.IsChecked == true ? "" : typed.Length > 0 ? typed : null;
            if (_layout.Run(() => saved = CredentialService.Save(Collect(), newPassword)))
            {
                _password.Text = "";
                Closed?.Invoke(F("„{0}“ wurde gespeichert.", "“{0}” was saved.", saved!.Name));
            }
        };
        _layout.Back.Click += (_, _) => Closed?.Invoke(null);
        _layout.Delete.Click += async (_, _) =>
        {
            if (_existing is { } credential && await DeleteAsync(this, credential, _layout.Message.Show))
            {
                Closed?.Invoke(F("„{0}“ wurde gelöscht.", "“{0}” was deleted.", credential.Name));
            }
        };
        Content = _layout;
    }

    public Action<string?>? Closed { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public TextBox UserBox => _user;

    public TextBox PasswordBox => _password;

    public void Load(Guid? credentialId)
    {
        _layout.Reset();
        _existing = credentialId is { } id ? CredentialService.Find(id) : null;
        var credential = _existing ?? new StoredCredential();
        _name.Text = credential.Name;
        _user.Text = credential.UserName;
        _domain.Text = credential.Domain;
        _notes.Text = credential.Notes;
        _password.Text = "";
        _password.Watermark = credential.HasPassword ? T("unverändert (gespeichert)", "unchanged (saved)") : T("nicht gespeichert – fragt beim Verbinden", "not saved – asks when connecting");
        _removePassword.IsChecked = false;
        _removePassword.IsVisible = credential.HasPassword;
        _passwordField.IsVisible = !AccessPolicy.ArePasswordsDisabled;

        _usage.Children.Clear();
        var connections = LibraryService.Connections().Where(connection => connection.CredentialId == credential.Id && _existing is not null)
            .OrderBy(connection => connection.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (connections.Count == 0)
        {
            _usage.Children.Add(new TextBlock { Text = T("Noch keine Verbindung verwendet diese Zugangsdaten.", "No connection uses these credentials yet."), TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"));
        }

        foreach (var connection in connections)
        {
            var line = new TextBlock { Text = $"{connection.Name} · {Protocols.NameOf(connection.Protocol)} · {Protocols.Address(connection)}", VerticalAlignment = VerticalAlignment.Center };
            var open = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new KindSign(connection.Protocol, 18), line } } }.Themed("MatButton.Ghost");
            var connectionId = connection.Id;
            open.Click += (_, _) => Ui.MainOf(this)?.ShowConnectionForm(connectionId);
            _usage.Children.Add(open);
        }

        _layout.SetHead("key", _existing?.Name ?? T("Neue Zugangsdaten", "New credentials"),
            _existing is null ? T("Benutzer und Passwort für viele Verbindungen", "User and password for many connections")
                : F("{0} · {1} Verbindung(en)", connections.Count == 1 ? "{0} · {1} connection" : "{0} · {1} connections", (credential.Domain.Length > 0 ? credential.Domain + "\\" : "") + credential.UserName, connections.Count));
        _layout.Delete.IsVisible = _existing is not null;
        _layout.Save.IsEnabled = _layout.Delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
    }

    public static async Task<bool> DeleteAsync(Control owner, StoredCredential credential, Action<string, InfoSeverity> show)
    {
        var used = CredentialService.UsageCount(credential.Id);
        var message = used == 0
            ? F("„{0}“ und das gespeicherte Passwort werden gelöscht.", "“{0}” and the saved password will be deleted.", credential.Name)
            : F("„{0}“ wird gelöscht. {1} Verbindung(en) behalten den Benutzer und fragen künftig nach dem Passwort.",
                used == 1 ? "“{0}” will be deleted. {1} connection keeps the user and will ask for the password from now on." : "“{0}” will be deleted. {1} connections keep the user and will ask for the password from now on.", credential.Name, used);
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Zugangsdaten löschen?", "Delete credentials?"), message, T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        try
        {
            CredentialService.Delete(credential.Id);
            show(F("„{0}“ wurde gelöscht.", "“{0}” was deleted.", credential.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    private StoredCredential Collect() => (_existing ?? new StoredCredential()) with
    {
        Name = _name.Text ?? "",
        UserName = _user.Text ?? "",
        Domain = _domain.Text ?? "",
        Notes = _notes.Text ?? "",
    };
}
