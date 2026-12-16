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
/// "Desk": the desk servers this computer knows (Matgate, MatDesk - everything that speaks the Desk-API v1; optional). A connection
/// of the type "Desk" is a Desk-ID on one of them ("Desk-ID @ Konto"). Each row: name, address, what the server is, who is signed in and how many
/// connections use it. Below: Desk-Server hinzufügen, Bearbeiten, Anmelden, Prüfen, Im Browser öffnen … Entfernen.
/// </summary>
public sealed class DeskPage : UserControl
{
    private readonly ListLayout<DeskAccount> _layout;
    private readonly Button _new = Ui.Button("plus", T("Desk-Server hinzufügen", "Add desk server"), "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _check = Ui.Button("plug", T("Prüfen", "Check"));
    private readonly Button _open = Ui.Button("external", T("Im Browser öffnen", "Open in the browser"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");

    public DeskPage()
    {
        _layout = new ListLayout<DeskAccount>("Desk",
            T("Ein Desk-Server (MatGate-Server oder MatDesk) vermittelt Fernwartung: ein PC meldet sich dort mit einer Desk-ID, du siehst ihn in dieser App wie einen Remote-Desktop. Der andere PC wird immer gefragt, bevor du etwas siehst. Eine Verbindung vom Typ „Desk“ nennt die Desk-ID und das Konto hier.", "A desk server (MatGate server or MatDesk) brokers remote support: a PC registers there with a Desk ID, and you see it in this app like a remote desktop. The other PC is always asked before you see anything. A connection of the type “Desk” names the Desk ID and the account here."),
            T("Name oder Adresse suchen", "Search name or address"), T("Desk-Server", "Desk servers"), Row);
        _layout.Toolbar.Changed += (_, _) => Refresh();
        _layout.Actions.Children.AddRange([_new, _edit, _signIn, _check, _open, _delete]);
        ActionBar.SetSeparated(_delete, true);
        _layout.SelectionChanged += (_, _) => ApplyButtons();
        _layout.ItemActivated += (_, account) => Ui.MainOf(this)?.ShowDeskForm(account.Id);
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowDeskForm(null);
        _edit.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                Ui.MainOf(this)?.ShowDeskForm(account.Id);
            }
        };
        _signIn.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                await DeskForm.SignInOrOutAsync(this, account, _layout.Message.Show);
            }
        };
        _check.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                await CheckAsync(account, _layout.Message.Show);
            }
        };
        _open.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                Ui.OpenExternal(DeskServers.BrowserAddress(account.Id));
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                await DeskForm.DeleteAsync(this, account, _layout.Message.Show);
            }
        };
        Content = _layout;
        Ui.WhileShown(this, () => SettingsService.Changed += OnChanged, () => SettingsService.Changed -= OnChanged, Refresh);
    }

    public ListBox List => _layout.List;

    public void ShowMessage(string text, InfoSeverity severity) => _layout.Message.Show(text, severity);

    public static async Task CheckAsync(DeskAccount account, Action<string, InfoSeverity> show)
    {
        show(F("Prüfe „{0}“ …", "Checking “{0}” …", account.Name), InfoSeverity.Info);
        try
        {
            var result = await DeskServers.RecheckAsync(account.Id);
            show(result.Message, result.IsDeskServer ? InfoSeverity.Success : InfoSeverity.Warning);
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
        }
    }

    public void Refresh()
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        _layout.ShowPolicy(AccessPolicy.IsMatgateDisabled
            ? T("Von deiner Organisation festgelegt: MatGate-Server und Desk sind ausgeschaltet (Richtlinie DisableMatgate).", "Set by your organization: MatGate servers and Desk are turned off (DisableMatgate policy).")
            : locked ? ListLayout<DeskAccount>.LockedNote(T("Desk-Server", "desk servers")) : null);
        var search = _layout.Toolbar.SearchText;
        var all = DeskServers.Accounts();
        var list = all.Where(account => search.Length == 0
                || account.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || account.ServerUrl.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var empty = all.Count == 0
            ? new EmptyState("share", T("Kein Desk-Server eingerichtet", "No desk server set up"), T("Diese App braucht keinen. Hast du einen MatGate-Server oder ein MatDesk für Fernwartung, trägst du den Server hier ein.", "This app doesn’t need one. If you have a MatGate server or a MatDesk for remote support, add the server here."), locked || AccessPolicy.IsMatgateDisabled ? null : NewButton())
            : new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Kein Desk-Server passt zur Suche.", "No desk server matches the search."));
        _layout.Show(list, account => account.Id, all.Count == 1 ? T("1 Desk-Server", "1 desk server") : F("{0} Desk-Server", "{0} desk servers", all.Count), empty);
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("Desk-Server hinzufügen", "Add desk server"), "MatButton.Primary");
        button.Click += (_, _) => Ui.MainOf(this)?.ShowDeskForm(null);
        return button;
    }

    private void OnChanged(object? sender, AppSettings settings) => Ui.Post(Refresh);

    private void ApplyButtons()
    {
        var account = _layout.SelectedItem;
        var allowed = !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled;
        _new.IsEnabled = allowed;
        _edit.IsEnabled = account is not null;
        _check.IsEnabled = _open.IsEnabled = _signIn.IsEnabled = account is not null && !AccessPolicy.IsMatgateDisabled;
        _signIn.Content = new IconLabel { Icon = account?.IsSignedIn == true ? "logout" : "login", Text = account?.IsSignedIn == true ? T("Abmelden", "Sign out") : T("Anmelden", "Sign in") };
        _delete.IsEnabled = account is not null && !AccessPolicy.IsConfigurationLocked;
    }

    private static Control Row(DeskAccount account)
    {
        var uses = LibraryService.Connections().Count(connection => connection.Protocol.IsDesk() && DeskServers.Resolve(connection.DeskAccountId, connection.DeskServerUrl)?.Id == account.Id);
        var details = new List<string> { account.ServerUrl };
        if (account.IsSignedIn)
        {
            details.Add(account.DisplayName.Length > 0 && account.DisplayName != account.UserName ? $"{account.DisplayName} ({account.UserName})" : account.UserName);
        }

        details.Add(uses == 1 ? T("1 Verbindung", "1 connection") : F("{0} Verbindungen", "{0} connections", uses));
        var text = new StackPanel
        {
            Margin = new Thickness(16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = account.Name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = string.Join(" · ", details), TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
            },
        };
        var kind = $"{DeskServers.DisplayKind(account.Kind)}{(account.Version.Length > 0 ? " " + account.Version : "")}";
        var state = account.IsSignedIn
            ? new StatePill(T("Angemeldet", "Signed in"), "check", Tone.Success)
            : new StatePill(account.LastChecked is not null ? kind : T("Nicht angemeldet", "Not signed in"), account.LastChecked is not null ? "plug" : "help-circle", Tone.Muted);
        ToolTip.SetTip(state, account.IsSignedIn ? kind : account.LastChecked is { } at ? F("Zuletzt geprüft {0}", "Last checked {0}", Formats.When(at)) : null);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 52 };
        row.Children.Add(Ui.IconTile("share", 44, 22));
        row.Children.Add(Ui.Cell(text, 0, 1));
        row.Children.Add(Ui.Cell(state, 0, 2));
        return row;
    }
}

/// <summary>
/// Add / edit a desk server: name, address (checked against <c>/app/api/desk/info</c> when it is saved), and the sign-in in the browser.
/// Buttons: Speichern, Anmelden/Abmelden, Prüfen, Zurück … Entfernen.
/// </summary>
public sealed class DeskForm : UserControl
{
    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new() { Watermark = T("Support Büro", "Support Office") };
    private readonly TextBox _url = new() { Watermark = "https://desk.example.com" };
    private readonly TextBlock _signInState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _check = Ui.Button("plug", T("Prüfen", "Check"));
    private DeskAccount? _existing;

    public DeskForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_url, T("Adresse", "Address"));
        var general = _layout.AddTab(T("Allgemein", "General"));
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _layout.Fields.Add(nameof(DeskAccount.Name), "Name", _name, T("Leer: der Name, den der Server selbst nennt.", "Empty: the name the server gives itself."), general),
            _layout.Fields.Add(nameof(DeskAccount.ServerUrl), T("Adresse", "Address"), _url, T("Die Adresse des Servers (MatGate-Server ab 0.66 oder MatDesk); die App prüft beim Speichern, ob er Desk spricht.", "The address of the server (MatGate server 0.66 or later, or MatDesk); when saving, the app checks whether it speaks Desk."), general),
            FormFields.Row(T("Anmeldung", "Sign-in"), T("Anmelden öffnet den Server im Browser: dort meldest du dich wie gewohnt an und lässt diesen Computer für die Fernwartung zu (der Server nennt die App „MatDesk“, weil die Desk-API nur diese Anmeldung kennt). Abmelden geht auch auf dem Server in den Einstellungen unter Geräte.", "Sign in opens the server in the browser: sign in there as usual and allow this computer for remote support (the server calls the app “MatDesk” because the Desk API only knows this sign-in). You can also sign out on the server in the settings under Devices."), _signInState, isLast: true),
        ]);

        _layout.Extra.Children.AddRange([_signIn, _check]);
        _signIn.Click += async (_, _) =>
        {
            if (await PersistAsync() is { } account)
            {
                await SignInOrOutAsync(this, account, _layout.Message.Show);
                Load(account.Id);
            }
        };
        _check.Click += async (_, _) =>
        {
            try
            {
                var result = await DeskServers.CheckAsync(_url.Text ?? "");
                _layout.Message.Show(result.Message, result.IsDeskServer ? InfoSeverity.Success : InfoSeverity.Warning);
            }
            catch (BusinessException exception)
            {
                _layout.Fields.ShowError(nameof(DeskAccount.ServerUrl), exception.Message);
            }
        };
        _layout.Save.Click += async (_, _) =>
        {
            if (await PersistAsync() is { } saved)
            {
                Closed?.Invoke(F("„{0}“ wurde gespeichert.", "“{0}” was saved.", saved.Name));
            }
        };
        _layout.Back.Click += (_, _) => Closed?.Invoke(null);
        _layout.Delete.Content = new IconLabel { Icon = "trash", Text = T("Entfernen", "Remove") };
        _layout.Delete.Click += async (_, _) =>
        {
            if (_existing is { } account && await DeleteAsync(this, account, _layout.Message.Show))
            {
                Closed?.Invoke(F("„{0}“ wurde entfernt.", "“{0}” was removed.", account.Name));
            }
        };
        Content = _layout;
    }

    public Action<string?>? Closed { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public TextBox UrlBox => _url;

    public void Load(Guid? accountId)
    {
        _layout.Reset();
        _existing = accountId is { } id ? DeskServers.Find(id) : null;
        _name.Text = _existing?.Name ?? "";
        _url.Text = _existing?.ServerUrl ?? "";
        _layout.SetHead("share", _existing?.Name ?? T("Desk-Server hinzufügen", "Add desk server"),
            _existing is null ? T("MatGate-Server oder MatDesk für Fernwartung", "MatGate server or MatDesk for remote support") : $"{DeskServers.DisplayKind(_existing.Kind)} · {_existing.ServerUrl}");
        _layout.Delete.IsVisible = _existing is not null;
        var allowed = !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled;
        _layout.Save.IsEnabled = _check.IsEnabled = allowed;
        _signIn.IsEnabled = !AccessPolicy.IsMatgateDisabled && (allowed || _existing is not null);
        _layout.Delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        var signedIn = _existing?.IsSignedIn == true;
        _signIn.Content = new IconLabel { Icon = signedIn ? "logout" : "login", Text = signedIn ? T("Abmelden", "Sign out") : T("Anmelden", "Sign in") };
        _signInState.Text = signedIn
            ? F("Angemeldet als {0} ({1}) – dieser Computer heißt dort „{2}“.", "Signed in as {0} ({1}) – this computer is called “{2}” there.", _existing!.DisplayName.Length > 0 ? _existing.DisplayName : _existing.UserName, _existing.UserName, Core.Infrastructure.AppInfo.MachineName)
            : T("Nicht angemeldet.", "Not signed in.");
    }

    /// <summary>Signs in (browser) or out, with the messages on <paramref name="show"/>.</summary>
    public static async Task SignInOrOutAsync(Control owner, DeskAccount account, Action<string, InfoSeverity> show)
    {
        try
        {
            if (account.IsSignedIn)
            {
                if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Abmelden?", "Sign out?"),
                        F("Dieser Computer wird bei „{0}“ abgemeldet. Desk-Verbindungen über diesen Server verbinden erst nach einer neuen Anmeldung wieder.", "This computer will be signed out of “{0}”. Desk connections via this server connect again only after you sign in again.", account.Name),
                        T("Abmelden", "Sign out")))
                {
                    return;
                }

                await DeskServers.SignOutAsync(account.Id);
                show(F("Bei „{0}“ abgemeldet.", "Signed out of “{0}”.", account.Name), InfoSeverity.Success);
                return;
            }

            show(F("Bitte im Browser bei „{0}“ anmelden und den Zugriff für die Fernwartung zulassen (der Server nennt ihn „MatDesk“) …", "Please sign in to “{0}” in the browser and allow access for remote support (the server calls it “MatDesk”) …", account.Name), InfoSeverity.Info);
            var signedIn = await DeskServers.SignInAsync(account.Id, Ui.OpenExternal);
            show(F("Bei „{0}“ angemeldet als {1}.", "Signed in to “{0}” as {1}.", account.Name, signedIn.UserName), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
        }
    }

    public static async Task<bool> DeleteAsync(Control owner, DeskAccount account, Action<string, InfoSeverity> show)
    {
        var uses = LibraryService.Connections().Count(connection => connection.Protocol.IsDesk() && DeskServers.Resolve(connection.DeskAccountId, connection.DeskServerUrl)?.Id == account.Id);
        var message = uses == 0
            ? F("„{0}“ wird von diesem Computer entfernt.", "“{0}” will be removed from this computer.", account.Name)
            : F("„{0}“ wird entfernt. {1} Desk-Verbindung(en) bleiben in der Bibliothek, verbinden aber erst wieder, wenn ein Konto für sie gewählt ist.", "“{0}” will be removed. {1} desk connection(s) stay in the library but connect again only once an account is chosen for them.", account.Name, uses);
        message += account.IsSignedIn ? T(" Dieser Computer meldet sich dort ab.", " This computer signs out there.") : T(" Auf dem Server selbst ändert sich nichts.", " Nothing changes on the server itself.");
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Desk-Server entfernen?", "Remove desk server?"), message, T("Entfernen", "Remove"), isDestructive: true))
        {
            return false;
        }

        try
        {
            if (account.IsSignedIn)
            {
                await DeskServers.SignOutAsync(account.Id);
            }

            DeskServers.Delete(account.Id);
            show(F("„{0}“ wurde entfernt.", "“{0}” was removed.", account.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    // Saves the form (a new account needs to exist before it can sign in); null when a field is wrong.
    private async Task<DeskAccount?> PersistAsync()
    {
        if (_existing is not null && AccessPolicy.IsConfigurationLocked)
        {
            return _existing;
        }

        DeskAccount? saved = null;
        return await _layout.RunAsync(async () => saved = await DeskServers.SaveAsync((_existing ?? new DeskAccount()) with { Name = _name.Text ?? "", ServerUrl = _url.Text ?? "" }))
            ? _existing = saved : null;
    }
}
