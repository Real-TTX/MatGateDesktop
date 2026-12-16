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
using MatGate.Sessions;

namespace MatGate.Pages;

/// <summary>
/// "Matgate": the Matgate servers this computer knows (optional - MatGate works without). Each row: name, address, who is signed in,
/// how many connections Matgate gives and how many go through it. Below: Matgate hinzufügen, Bearbeiten, Anmelden, Prüfen, Im Browser
/// öffnen … Entfernen.
/// </summary>
public sealed class MatgatePage : UserControl
{
    private readonly ListLayout<MatgateAccount> _layout;
    private readonly Button _new = Ui.Button("plus", T("MatGate-Server hinzufügen", "Add MatGate server"), "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _check = Ui.Button("plug", T("Prüfen", "Check"));
    private readonly Button _open = Ui.Button("external", T("Im Browser öffnen", "Open in the browser"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");

    public MatgatePage()
    {
        _layout = new ListLayout<MatgateAccount>(T("MatGate-Server", "MatGate servers"),
            T("Der MatGate-Server ist ein Gateway für Remote-Verbindungen im Browser. Angemeldet zeigt diese App die Verbindungen, mit denen du dort arbeiten darfst, und verbindet sich über den Server mit ihnen – mit eigener Engine und den Passwörtern von diesem Computer.", "The MatGate server is a gateway for remote connections in the browser. Once signed in, this app shows the connections you may work with there and connects to them through the server – with its own engine and the passwords from this computer."),
            T("Name oder Adresse suchen", "Search name or address"), T("MatGate-Server", "MatGate servers"), Row);
        _layout.Toolbar.Changed += (_, _) => Refresh();
        _layout.Actions.Children.AddRange([_new, _edit, _signIn, _check, _open, _delete]);
        ActionBar.SetSeparated(_delete, true);
        _layout.SelectionChanged += (_, _) => ApplyButtons();
        _layout.ItemActivated += (_, account) => Ui.MainOf(this)?.ShowMatgateForm(account.Id);
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowMatgateForm(null);
        _edit.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                Ui.MainOf(this)?.ShowMatgateForm(account.Id);
            }
        };
        _signIn.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                await MatgateForm.SignInOrOutAsync(this, account, _layout.Message.Show);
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
                Ui.OpenExternal(MatgateService.BrowserAddress(account.Id));
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } account)
            {
                await MatgateForm.DeleteAsync(this, account, _layout.Message.Show);
            }
        };
        Content = _layout;
        Ui.WhileShown(this, () => SettingsService.Changed += OnChanged, () => SettingsService.Changed -= OnChanged, Refresh);
    }

    public ListBox List => _layout.List;

    public void ShowMessage(string text, InfoSeverity severity) => _layout.Message.Show(text, severity);

    public static async Task CheckAsync(MatgateAccount account, Action<string, InfoSeverity> show)
    {
        show(F("Prüfe „{0}“ …", "Checking “{0}” …", account.Name), InfoSeverity.Info);
        try
        {
            var result = await MatgateService.CheckAsync(account.ServerUrl, account.Id);
            show(result.Message, result.IsMatgate ? InfoSeverity.Success : InfoSeverity.Warning);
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
            ? T("Von deiner Organisation festgelegt: MatGate-Server sind ausgeschaltet (Richtlinie DisableMatgate).", "Set by your organization: MatGate servers are turned off (DisableMatgate policy).")
            : locked ? ListLayout<MatgateAccount>.LockedNote(T("MatGate-Server", "MatGate servers")) : null);
        var search = _layout.Toolbar.SearchText;
        var all = MatgateService.Accounts();
        var list = all.Where(account => search.Length == 0
                || account.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || account.ServerUrl.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(account => account.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var empty = all.Count == 0
            ? new EmptyState("server", T("Kein MatGate-Server eingerichtet", "No MatGate server set up"), T("Diese App braucht keinen MatGate-Server. Hast du einen, trägst du ihn hier ein.", "This app doesn’t need a MatGate server. If you have one, add it here."), locked || AccessPolicy.IsMatgateDisabled ? null : NewButton())
            : new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Kein MatGate-Server passt zur Suche.", "No MatGate server matches the search."));
        _layout.Show(list, account => account.Id, all.Count == 1 ? T("1 MatGate-Server", "1 MatGate server") : F("{0} MatGate-Server", "{0} MatGate servers", all.Count), empty);
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("MatGate-Server hinzufügen", "Add MatGate server"), "MatButton.Primary");
        button.Click += (_, _) => Ui.MainOf(this)?.ShowMatgateForm(null);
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

    private static Control Row(MatgateAccount account)
    {
        var through = LibraryService.Connections().Count(connection => connection.MatgateAccountId == account.Id);
        var library = account.IsSignedIn ? MatgateService.Library(account.Id) : null;
        var details = new List<string> { account.ServerUrl };
        if (account.IsSignedIn)
        {
            details.Add(account.DisplayName.Length > 0 && account.DisplayName != account.UserName ? $"{account.DisplayName} ({account.UserName})" : account.UserName);
        }

        if (library is not null)
        {
            details.Add(library.Connections.Count == 1 ? T("1 Verbindung auf dem Server", "1 connection on the server") : F("{0} Verbindungen auf dem Server", "{0} connections on the server", library.Connections.Count));
        }

        details.Add(through == 1 ? T("1 eigene darüber", "1 of your own via it") : F("{0} eigene darüber", "{0} of your own via it", through));

        // Files, websites and databases come in Matgate's library from 0.59 on: an older Matgate lists only remote desktops and terminals.
        if (Version.TryParse(account.LastVersion.Split('-')[0], out var version) && version < new Version(0, 59))
        {
            details.Add(F("MatGate-Server {0}: Dateien, Websites und Datenbanken erst ab 0.59 – bitte den Server aktualisieren", "MatGate server {0}: files, websites and databases only from 0.59 on – please update the server", account.LastVersion));
        }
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
        var state = account.IsSignedIn
            ? new StatePill(T("Angemeldet", "Signed in"), "check", Tone.Success)
            : account.LastChecked is not null
                ? new StatePill(account.LastVersion.Length > 0 ? F("MatGate-Server {0}", "MatGate server {0}", account.LastVersion) : T("Erreichbar", "Reachable"), "plug", Tone.Muted)
                : new StatePill(T("Nicht angemeldet", "Not signed in"), "help-circle", Tone.Muted);
        ToolTip.SetTip(state, account.IsSignedIn
            ? F("Bibliothek zuletzt gelesen {0}", "Library last read {0}", Formats.When(account.LibraryFetched))
            : account.LastChecked is { } at ? F("Zuletzt geprüft {0}", "Last checked {0}", Formats.When(at)) : null);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 52 };
        row.Children.Add(Ui.IconTile("server", 44, 22));
        row.Children.Add(Ui.Cell(text, 0, 1));
        row.Children.Add(Ui.Cell(state, 0, 2));
        return row;
    }
}

/// <summary>
/// Add / edit a Matgate. Tabs: Allgemein (name, address, sign-in) | Verbindungen (Matgate's library: Verbinden, In Bibliothek
/// übernehmen, Neu in Matgate, Bearbeiten, Aktualisieren - as far as Matgate allows; deleting on <see cref="MatgateConnectionForm"/>).
/// Buttons: Speichern, Anmelden/Abmelden, Prüfen, Zurück … Entfernen.
/// </summary>
public sealed class MatgateForm : UserControl
{
    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new() { Watermark = T("MatGate Büro", "MatGate Office") };
    private readonly TextBox _url = new() { Watermark = "https://matgate.example.com" };
    private readonly TextBlock _signInState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _check = Ui.Button("plug", T("Prüfen", "Check"));
    private readonly DataTable<MatgateConnectionItem> _connections = new(T("Verbindungen auf dem Server", "Connections on the server")) { Height = 340 };
    private readonly TextBlock _libraryState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _connect = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _takeOver = Ui.Button("download", T("Übernehmen", "Take over"));
    private readonly Button _reload = Ui.Button("refresh", T("Aktualisieren", "Refresh"));
    private readonly Button _newInMatgate = Ui.Button("plus", T("Neu auf dem Server", "New on the server"));
    private readonly Button _editInMatgate = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly TabItem _connectionsTab;
    private MatgateAccount? _existing;

    public MatgateForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_url, T("Adresse", "Address"));
        var general = _layout.AddTab(T("Allgemein", "General"));
        _connectionsTab = _layout.AddTab(T("Verbindungen", "Connections"));
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _layout.Fields.Add(nameof(MatgateAccount.Name), "Name", _name, tab: general),
            _layout.Fields.Add(nameof(MatgateAccount.ServerUrl), T("Adresse", "Address"), _url, T("Die Adresse, unter der du den MatGate-Server im Browser öffnest.", "The address at which you open the MatGate server in the browser."), general),
            FormFields.Row(T("Anmeldung", "Sign-in"), T("Anmelden öffnet den MatGate-Server im Browser: dort meldest du dich wie gewohnt an und lässt diese App auf diesem Computer zu. Abmelden geht auch auf dem Server unter Einstellungen › Sicherheit › Geräte.", "Sign in opens the MatGate server in the browser: sign in there as usual and allow this app on this computer. You can also sign out on the server under Settings › Security › Devices."), _signInState, isLast: true),
        ]);

        _connections
            .AddColumn("Name", "2*", item => DataTable<MatgateConnectionItem>.TextCell(item.Name, isStrong: true))
            .AddColumn(T("Protokoll", "Protocol"), "110", item => DataTable<MatgateConnectionItem>.TextCell(item.ProtocolKind is { } kind ? Protocols.Of(kind).Name : item.Protocol))
            .AddColumn(T("Adresse", "Address"), "2*", item => DataTable<MatgateConnectionItem>.TextCell(item.Port > 0 ? $"{item.Host}:{item.Port}" : item.Host))
            .AddColumn(T("Ordner", "Folder"), "1.5*", item => DataTable<MatgateConnectionItem>.TextCell(item.Folder.Length > 0 ? item.Folder.Replace("/", " › ") : "–", "Mat.TextMuted"))
            .AddColumn(T("Recht", "Access"), "110", item => DataTable<MatgateConnectionItem>.TextCell(LevelName(item.Level), "Mat.TextMuted"))
            .AddColumn(T("Eigene", "Own"), "120", item => DataTable<MatgateConnectionItem>.TextCell(_existing is { } account && MatgateService.TakenOver(account.Id, item.Id) is not null ? T("übernommen", "taken over") : "–", "Mat.TextMuted"));
        _connections.SelectionChanged += (_, _) => ApplyLibraryButtons();
        _connections.ItemActivated += async (_, item) => await ConnectAsync(item);
        var libraryActions = new ActionBar { Children = { _connect, _takeOver, _newInMatgate, _editInMatgate, _reload } };
        libraryActions.ServeAsMenuOf(_connections.List);
        ToolTip.SetTip(_takeOver, T("In die eigene Bibliothek übernehmen", "Take over into your own library"));
        EditLayout.ColumnOf(_connectionsTab).Children.AddRange([_libraryState, _connections, libraryActions]);
        _newInMatgate.Click += (_, _) =>
        {
            if (_existing is { } account)
            {
                Ui.MainOf(this)?.ShowMatgateConnectionForm(account.Id, null);
            }
        };
        _editInMatgate.Click += (_, _) =>
        {
            if (_existing is { } account && _connections.SelectedItem is { } item)
            {
                Ui.MainOf(this)?.ShowMatgateConnectionForm(account.Id, item.Id);
            }
        };
        _connect.Click += async (_, _) =>
        {
            if (_connections.SelectedItem is { } item)
            {
                await ConnectAsync(item);
            }
        };
        _takeOver.Click += (_, _) => TakeOver();
        _reload.Click += async (_, _) => await ReloadAsync();

        _layout.Extra.Children.AddRange([_signIn, _check]);
        _signIn.Click += async (_, _) =>
        {
            if (Persist() is { } account)
            {
                await SignInOrOutAsync(this, account, _layout.Message.Show);
                Load(account.Id);
            }
        };
        _check.Click += async (_, _) =>
        {
            try
            {
                var result = await MatgateService.CheckAsync(_url.Text ?? "", _existing?.Id);
                _layout.Message.Show(result.Message, result.IsMatgate ? InfoSeverity.Success : InfoSeverity.Warning);
            }
            catch (BusinessException exception)
            {
                _layout.Fields.ShowError(nameof(MatgateAccount.ServerUrl), exception.Message);
            }
        };
        _layout.Save.Click += (_, _) =>
        {
            if (Persist() is { } saved)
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

    public DataTable<MatgateConnectionItem> Connections => _connections;

    public void Load(Guid? accountId)
    {
        _layout.Reset();
        _existing = accountId is { } id ? MatgateService.Find(id) : null;
        _name.Text = _existing?.Name ?? "";
        _url.Text = _existing?.ServerUrl ?? "";
        _layout.SetHead("server", _existing?.Name ?? T("MatGate-Server hinzufügen", "Add MatGate server"), _existing?.ServerUrl ?? T("Ein MatGate-Server als Gateway", "A MatGate server as a gateway"));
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
        _connectionsTab.IsVisible = signedIn;
        ShowLibrary();
    }

    /// <summary>Signs in (browser) or out, with the messages on <paramref name="show"/>.</summary>
    public static async Task SignInOrOutAsync(Control owner, MatgateAccount account, Action<string, InfoSeverity> show)
    {
        try
        {
            if (account.IsSignedIn)
            {
                if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Abmelden?", "Sign out?"),
                        F("Dieser Computer wird bei „{0}“ abgemeldet. Eigene Verbindungen über diesen MatGate-Server verbinden erst nach einer neuen Anmeldung wieder.", "This computer will be signed out of “{0}”. Your own connections via this MatGate server connect again only after you sign in again.", account.Name),
                        T("Abmelden", "Sign out")))
                {
                    return;
                }

                await MatgateService.SignOutAsync(account.Id);
                show(F("Bei „{0}“ abgemeldet.", "Signed out of “{0}”.", account.Name), InfoSeverity.Success);
                return;
            }

            show(F("Bitte im Browser bei „{0}“ anmelden und diese App zulassen …", "Please sign in to “{0}” in the browser and allow this app …", account.Name), InfoSeverity.Info);
            var signedIn = await MatgateService.SignInAsync(account.Id, Ui.OpenExternal);
            var library = await MatgateService.RefreshLibraryAsync(account.Id);
            show(library.Connections.Count == 1
                ? F("Bei „{0}“ angemeldet als {1}: 1 Verbindung.", "Signed in to “{0}” as {1}: 1 connection.", account.Name, signedIn.UserName)
                : F("Bei „{0}“ angemeldet als {1}: {2} Verbindungen.", "Signed in to “{0}” as {1}: {2} connections.", account.Name, signedIn.UserName, library.Connections.Count), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
        }
    }

    public static async Task<bool> DeleteAsync(Control owner, MatgateAccount account, Action<string, InfoSeverity> show)
    {
        var through = LibraryService.Connections().Count(connection => connection.MatgateAccountId == account.Id);
        var message = through == 0
            ? F("„{0}“ wird von diesem Computer entfernt.", "“{0}” will be removed from this computer.", account.Name)
            : F("„{0}“ wird entfernt. {1} Verbindung(en) verbinden danach wieder direkt.", "“{0}” will be removed. {1} connection(s) will then connect directly again.", account.Name, through);
        message += account.IsSignedIn ? T(" Dieser Computer meldet sich dort ab.", " This computer signs out there.") : T(" Auf dem MatGate-Server selbst ändert sich nichts.", " Nothing changes on the MatGate server itself.");
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("MatGate-Server entfernen?", "Remove MatGate server?"), message, T("Entfernen", "Remove"), isDestructive: true))
        {
            return false;
        }

        try
        {
            if (account.IsSignedIn)
            {
                await MatgateService.SignOutAsync(account.Id);
            }

            MatgateService.Delete(account.Id);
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
    private MatgateAccount? Persist()
    {
        MatgateAccount? saved = null;
        if (_existing is not null && AccessPolicy.IsConfigurationLocked)
        {
            return _existing;
        }

        return _layout.Run(() => saved = MatgateService.Save(Collect())) ? _existing = saved : null;
    }

    private void ShowLibrary()
    {
        var library = _existing is { IsSignedIn: true } account ? MatgateService.Library(account.Id) : null;
        _connections.SetItems(library?.Connections ?? [], item => item.Id);
        _connections.EmptyText = library is null ? T("Noch nicht gelesen – „Aktualisieren“ holt die Verbindungen.", "Not read yet – “Refresh” fetches the connections.") : T("Der MatGate-Server gibt dir keine Remote-Desktops oder Terminals.", "The MatGate server gives you no remote desktops or terminals.");
        _libraryState.Text = library is null
            ? ""
            : F("Die Remote-Desktops und Terminals, mit denen du auf dem MatGate-Server arbeiten darfst – ohne Passwörter. Hat der Server das Passwort gespeichert oder darfst du nur ansehen, läuft die Sitzung auf dem Server. Zuletzt gelesen {0}.", "The remote desktops and terminals you may work with on the MatGate server – without passwords. If the server has stored the password or you may only view, the session runs on the server. Last read {0}.", Formats.When(_existing!.LibraryFetched));
        ApplyLibraryButtons();
    }

    private void ApplyLibraryButtons()
    {
        var item = _connections.SelectedItem;
        var library = _existing is { IsSignedIn: true } signedIn ? MatgateService.Library(signedIn.Id) : null;
        _connect.IsEnabled = item?.ProtocolKind is not null && !(item.IsWatchOnly && item.ProtocolKind == ConnectionProtocol.Ssh);
        _takeOver.IsEnabled = item is not null && !AccessPolicy.IsConfigurationLocked
            && (_existing is not { } account || MatgateService.TakenOver(account.Id, item.Id) is null);
        _reload.IsEnabled = _existing?.IsSignedIn == true;
        // What Matgate allows this user: create (own or shared), change ("Bearbeiten"), delete ("Verwalten").
        _newInMatgate.IsVisible = library?.User.CanCreate == true;
        _editInMatgate.IsEnabled = item?.CanEdit == true;
        _editInMatgate.IsVisible = library?.Connections.Any(connection => connection.CanEdit) == true;
    }

    /// <summary>Back from a connection in Matgate: the list as Matgate has it now, and what happened.</summary>
    public void ShowLibraryMessage(string text, InfoSeverity severity)
    {
        _existing = _existing is { } account ? MatgateService.Find(account.Id) : null;
        ShowLibrary();
        _layout.Message.Show(text, severity);
    }

    public static string LevelName(string level) => level switch
    {
        "ReadOnly" => T("Ansehen", "View"),
        "Connect" => T("Verbinden", "Connect"),
        "Edit" => T("Bearbeiten", "Edit"),
        "Manage" => T("Verwalten", "Manage"),
        _ => level,
    };

    private async Task ConnectAsync(MatgateConnectionItem item)
    {
        if (_existing is not { } account)
        {
            return;
        }

        try
        {
            await SessionLauncher.OpenAsync(MatgateService.TakenOver(account.Id, item.Id) ?? MatgateService.AsConnection(account.Id, item), Ui.WindowOf(this));
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void TakeOver()
    {
        if (_existing is not { } account || _connections.SelectedItem is not { } item)
        {
            return;
        }

        try
        {
            var connection = MatgateService.TakeOver(account.Id, item.Id);
            _layout.Message.Show(F("„{0}“ steht jetzt in der eigenen Bibliothek und verbindet über „{1}“.", "“{0}” is now in your own library and connects via “{1}”.", connection.Name, account.Name), InfoSeverity.Success);
            ShowLibrary();
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task ReloadAsync()
    {
        if (_existing is not { } account)
        {
            return;
        }

        try
        {
            var library = await MatgateService.RefreshLibraryAsync(account.Id);
            _existing = MatgateService.Find(account.Id);
            ShowLibrary();
            _layout.Message.Show(library.Connections.Count == 1 ? T("1 Verbindung vom MatGate-Server.", "1 connection from the MatGate server.") : F("{0} Verbindungen vom MatGate-Server.", "{0} connections from the MatGate server.", library.Connections.Count), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
            Load(account.Id);
        }
    }

    private MatgateAccount Collect() => (_existing ?? new MatgateAccount()) with
    {
        Name = _name.Text ?? "",
        ServerUrl = _url.Text ?? "",
    };
}
