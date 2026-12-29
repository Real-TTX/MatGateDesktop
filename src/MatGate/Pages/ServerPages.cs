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
/// "Server": the MatGate servers and MatDesk servers this computer knows, one list (<see cref="ServerSources"/>; optional - MatGate works without). Each row:
/// name, address, what the server is, who is signed in, how many connections it gives and how many wait in its queue. Below: Server hinzufügen, Bearbeiten,
/// Anmelden, Prüfen, Im Browser öffnen … Entfernen. In the menu each server is a node of the tree with its connections and desk pages.
/// </summary>
public sealed class ServersPage : UserControl
{
    private readonly ListLayout<ServerSource> _layout;
    private readonly Button _new = Ui.Button("plus", T("Server hinzufügen", "Add server"), "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _check = Ui.Button("plug", T("Prüfen", "Check"));
    private readonly Button _open = Ui.Button("external", T("Im Browser öffnen", "Open in the browser"));
    private readonly Button _delete = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");

    public ServersPage()
    {
        _layout = new ListLayout<ServerSource>(T("Server", "Servers"),
            T("MatGate-Server vermitteln Verbindungen und Fernwartung, MatDesk nur Fernwartung.", "MatGate servers offer connections and remote support, MatDesk remote support only."),
            T("Name oder Adresse suchen", "Search name or address"), T("Server", "Servers"), Row);
        _layout.Toolbar.Changed += (_, _) => Refresh();
        _layout.Actions.Children.AddRange([_new, _edit, _signIn, _check, _open, _delete]);
        ActionBar.SetSeparated(_delete, true);
        _layout.SelectionChanged += (_, _) => ApplyButtons();
        _layout.ItemActivated += (_, source) => Ui.MainOf(this)?.ShowServerForm(source.Id);
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowServerForm(null);
        _edit.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } source)
            {
                Ui.MainOf(this)?.ShowServerForm(source.Id);
            }
        };
        _signIn.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } source)
            {
                await ServerForm.SignInOrOutAsync(this, source, _layout.Message.Show);
            }
        };
        _check.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } source)
            {
                await CheckAsync(source, _layout.Message.Show);
            }
        };
        _open.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } source)
            {
                Ui.OpenExternal(source.ServerUrl + "/");
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } source)
            {
                await ServerForm.DeleteAsync(this, source, _layout.Message.Show);
            }
        };
        Content = _layout;
        Ui.WhileShown(
            this,
            () =>
            {
                SettingsService.Changed += OnSettingsChanged;
                ServerSources.Changed += OnChanged;
            },
            () =>
            {
                SettingsService.Changed -= OnSettingsChanged;
                ServerSources.Changed -= OnChanged;
            },
            Refresh);
    }

    public ListBox List => _layout.List;

    public void ShowMessage(string text, InfoSeverity severity) => _layout.Message.Show(text, severity);

    public static async Task CheckAsync(ServerSource source, Action<string, InfoSeverity> show)
    {
        show(F("Prüfe „{0}“ …", "Checking “{0}” …", source.Name), InfoSeverity.Info);
        try
        {
            var result = await ServerSources.RecheckAsync(source.Id);
            show(result.Message, result.IsServer ? InfoSeverity.Success : InfoSeverity.Warning);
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
            ? T("Von deiner Organisation festgelegt: MatGate-Server und MatDesk sind ausgeschaltet (Richtlinie DisableMatgate).", "Set by your organization: MatGate servers and MatDesk are turned off (DisableMatgate policy).")
            : locked ? ListLayout<ServerSource>.LockedNote(T("Server", "servers")) : null);
        var search = _layout.Toolbar.SearchText;
        var all = ServerSources.All();
        var list = all.Where(source => search.Length == 0
                || source.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || source.ServerUrl.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        var empty = all.Count == 0
            ? new EmptyState("server", T("Kein Server eingerichtet", "No server set up"), T("Diese App braucht keinen Server. Hast du einen, trägst du ihn hier ein.", "This app needs no server. If you have one, add it here."), locked || AccessPolicy.IsMatgateDisabled ? null : NewButton())
            : new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Kein Server passt zur Suche.", "No server matches the search."));
        _layout.Show(list, source => source.Id, all.Count == 1 ? T("1 Server", "1 server") : F("{0} Server", "{0} servers", all.Count), empty);
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("Server hinzufügen", "Add server"), "MatButton.Primary");
        button.Click += (_, _) => Ui.MainOf(this)?.ShowServerForm(null);
        return button;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(Refresh);

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void ApplyButtons()
    {
        var source = _layout.SelectedItem;
        var allowed = !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled;
        _new.IsEnabled = allowed;
        _edit.IsEnabled = source is not null;
        _check.IsEnabled = _open.IsEnabled = _signIn.IsEnabled = source is not null && !AccessPolicy.IsMatgateDisabled;
        var signedIn = source?.IsSignedIn == true;
        _signIn.Content = new IconLabel { Icon = signedIn ? "logout" : "login", Text = signedIn ? T("Abmelden", "Sign out") : T("Anmelden", "Sign in") };
        _delete.IsEnabled = source is not null && !AccessPolicy.IsConfigurationLocked;
    }

    private static Control Row(ServerSource source)
    {
        var details = new List<string> { source.ServerUrl };
        if (source.IsPartlySignedIn)
        {
            details.Add(source.DisplayName.Length > 0 && source.DisplayName != source.UserName ? $"{source.DisplayName} ({source.UserName})" : source.UserName);
        }

        if (source is { HasLibrary: true, Matgate: { } matgate } && MatgateService.Library(matgate.Id) is { } library)
        {
            details.Add(library.Connections.Count == 1 ? T("1 Verbindung auf dem Server", "1 connection on the server") : F("{0} Verbindungen auf dem Server", "{0} connections on the server", library.Connections.Count));
        }

        if (source.Matgate is { } account)
        {
            var through = LibraryService.Connections().Count(connection => connection.MatgateAccountId == account.Id);
            details.Add(through == 1 ? T("1 eigene darüber", "1 of your own via it") : F("{0} eigene darüber", "{0} of your own via it", through));

            // Files, websites and databases come in Matgate's library from 0.59 on: an older Matgate lists only remote desktops and terminals.
            if (Version.TryParse(account.LastVersion.Split('-')[0], out var version) && version < new Version(0, 59))
            {
                details.Add(F("MatGate-Server {0}: Dateien, Websites und Datenbanken erst ab 0.59 – bitte den Server aktualisieren", "MatGate server {0}: files, websites and databases only from 0.59 on – please update the server", account.LastVersion));
            }
        }

        if (ServerSources.Queue(source.Id) is { } queue)
        {
            details.Add(queue.Count == 1 ? T("1 wartet", "1 waiting") : F("{0} warten", "{0} waiting", queue.Count));
        }

        var text = new StackPanel
        {
            Margin = new Thickness(16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = source.Name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = string.Join(" · ", details), TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
            },
        };
        var kind = ServerSources.DisplayKind(source);
        var state = source switch
        {
            { IsSignedIn: true } => new StatePill(T("Angemeldet", "Signed in"), "check", Tone.Success),
            { IsPartlySignedIn: true } => new StatePill(T("Teilweise angemeldet", "Partly signed in"), "login", Tone.Warning),
            _ => new StatePill(kind, "plug", Tone.Muted),
        };
        ToolTip.SetTip(state, source.IsSignedIn ? kind : PartsText(source));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 52 };
        row.Children.Add(Ui.IconTile(source.Kind == ServerSourceKind.Matgate ? "server" : "share", 44, 22));
        row.Children.Add(Ui.Cell(text, 0, 1));
        row.Children.Add(Ui.Cell(state, 0, 2));
        return row;
    }

    /// <summary>Which part of a server is signed in: "Verbindungen: angemeldet · Fernwartung: nicht angemeldet".</summary>
    public static string PartsText(ServerSource source)
    {
        string State(bool signedIn) => signedIn ? T("angemeldet", "signed in") : T("nicht angemeldet", "not signed in");
        var parts = new List<string>();
        if (source.Matgate is { } matgate)
        {
            parts.Add(F("Verbindungen: {0}", "Connections: {0}", State(matgate.IsSignedIn)));
        }

        parts.Add(source.Desk is { } desk
            ? F("Fernwartung: {0}", "Remote support: {0}", State(desk.IsSignedIn))
            : T("Fernwartung: nicht verfügbar (erst ab MatGate-Server 0.66)", "Remote support: not available (only from MatGate server 0.66 on)"));
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// Add / edit a server. Tabs: Allgemein (name, address - a new one is asked what it is: MatGate server, MatDesk or neither -, what it is, the sign-in of its
/// parts) | Verbindungen (a MatGate server's library: Verbinden, Neu auf dem Server, Bearbeiten, Duplizieren, In Bibliothek übernehmen, Aktualisieren … Löschen - as far as
/// the server allows; the same as <see cref="ServerConnectionsPage"/>). Buttons: Speichern, Anmelden/Abmelden, Prüfen, Im Browser öffnen, Zurück … Entfernen.
/// </summary>
public sealed class ServerForm : UserControl
{
    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new() { Watermark = T("MatGate Büro", "MatGate Office") };
    private readonly TextBox _url = new() { Watermark = "https://matgate.example.com" };
    private readonly TextBlock _kind = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _signInState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly MatSettingRow _kindRow;
    private readonly Button _signIn = Ui.Button("login", T("Anmelden", "Sign in"));
    private readonly Button _check = Ui.Button("plug", T("Prüfen", "Check"));
    private readonly Button _browser = Ui.Button("external", T("Im Browser öffnen", "Open in the browser"));
    private readonly DataTable<MatgateConnectionItem> _connections = new(T("Verbindungen auf dem Server", "Connections on the server")) { Height = 340 };
    private readonly TextBlock _libraryState = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _connect = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _takeOver = Ui.Button("download", T("Übernehmen", "Take over"));
    private readonly AgentSetupButton _agent = new();
    private readonly Button _reload = Ui.Button("refresh", T("Aktualisieren", "Refresh"));
    private readonly Button _newInMatgate = Ui.Button("plus", T("Neu auf dem Server", "New on the server"));
    private readonly Button _editInMatgate = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _duplicateInMatgate = Ui.Button("copy", T("Duplizieren", "Duplicate"));
    private readonly Button _deleteInMatgate = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private readonly TabItem _connectionsTab;
    private ServerSource? _existing;
    private MatgateLibrary? _shownLibrary;

    public ServerForm()
    {
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_url, T("Adresse", "Address"));
        var general = _layout.AddTab(T("Allgemein", "General"));
        _connectionsTab = _layout.AddTab(T("Verbindungen", "Connections"));
        _kindRow = FormFields.Row(T("Art", "Kind"), null, _kind);
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _layout.Fields.Add(nameof(ServerSource.Name), "Name", _name, T("Leer: der Name, den der Server selbst nennt.", "Empty: the name the server gives itself."), general),
            _layout.Fields.Add(nameof(ServerSource.ServerUrl), T("Adresse", "Address"), _url, T("Die Adresse, unter der du den Server im Browser öffnest.", "The address you open the server with in the browser."), general),
            _kindRow,
            FormFields.Row(T("Anmeldung", "Sign-in"), T("Du meldest dich im Browser an und lässt diese App zu. Bei einem MatGate-Server zweimal: für Verbindungen und für Fernwartung.", "You sign in in the browser and allow this app. At a MatGate server twice: for connections and for remote support."), _signInState, isLast: true),
        ]);

        _connections
            .AddColumn("Name", "2*", item => DataTable<MatgateConnectionItem>.TextCell(item.Name, isStrong: true))
            .AddColumn(T("Protokoll", "Protocol"), "110", item => DataTable<MatgateConnectionItem>.TextCell(item.ProtocolKind is { } kind ? Protocols.NameOf(kind) : item.Protocol))
            .AddColumn(T("Adresse", "Address"), "2*", item => DataTable<MatgateConnectionItem>.TextCell(item.Port > 0 ? $"{item.Host}:{item.Port}" : item.Host))
            .AddColumn(T("Ordner", "Folder"), "1.5*", item => DataTable<MatgateConnectionItem>.TextCell(item.Folder.Length > 0 ? item.Folder.Replace("/", " › ") : "–", "Mat.TextMuted"))
            .AddColumn(T("Recht", "Access"), "110", item => DataTable<MatgateConnectionItem>.TextCell(LevelName(item.Level), "Mat.TextMuted"))
            .AddColumn(T("Eigene", "Own"), "120", item => DataTable<MatgateConnectionItem>.TextCell(Account is { } account && MatgateService.TakenOver(account.Id, item.Id) is not null ? T("übernommen", "taken over") : "–", "Mat.TextMuted"));
        _connections.SelectionChanged += (_, _) => ApplyLibraryButtons();
        _connections.ItemActivated += async (_, item) => await ConnectAsync(item);
        var libraryActions = new ActionBar { Children = { _connect, _newInMatgate, _editInMatgate, _duplicateInMatgate, _takeOver, _reload, _deleteInMatgate } };
        ActionBar.SetSeparated(_deleteInMatgate, true);
        libraryActions.ServeAsMenuOf(_connections.List);
        ToolTip.SetTip(_takeOver, T("In die eigene Bibliothek übernehmen", "Take over into your own library"));
        EditLayout.ColumnOf(_connectionsTab).Children.AddRange([new DockPanel { Children = { Ui.Docked(_agent, Dock.Right), _libraryState } }, _connections, libraryActions]);
        _agent.Margin = new Avalonia.Thickness(12, 0, 0, 0);
        _connections.Margin = new Avalonia.Thickness(0, 12);
        _libraryState.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        _newInMatgate.Click += (_, _) =>
        {
            if (Account is { } account)
            {
                Ui.MainOf(this)?.ShowMatgateConnectionForm(account.Id, null);
            }
        };
        _editInMatgate.Click += (_, _) =>
        {
            if (Account is { } account && _connections.SelectedItem is { } item)
            {
                Ui.MainOf(this)?.ShowMatgateConnectionForm(account.Id, item.Id);
            }
        };
        _duplicateInMatgate.Click += (_, _) =>
        {
            if (Account is { } account && _connections.SelectedItem is { } item)
            {
                Ui.MainOf(this)?.DuplicateOnServer(account.Id, item);
            }
        };
        _deleteInMatgate.Click += async (_, _) =>
        {
            if (Account is { } account && _connections.SelectedItem is { } item)
            {
                await MatgateConnectionForm.DeleteAsync(this, account.Id, item, ShowLibraryMessage);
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
        _agent.Told = ShowLibraryMessage;
        _reload.Click += async (_, _) => await ReloadAsync();

        _layout.Extra.Children.AddRange([_signIn, _check, _browser]);
        _signIn.Click += async (_, _) => await SignInAsync();
        _check.Click += async (_, _) =>
        {
            try
            {
                var result = _existing is { } source && ServerSourcesSameAddress(source) ? await ServerSources.RecheckAsync(source.Id) : await ServerSources.CheckAsync(_url.Text ?? "");
                _layout.Message.Show(result.Message, result.IsServer ? InfoSeverity.Success : InfoSeverity.Warning);
                if (_existing is { } checkedSource)
                {
                    Load(checkedSource.Id);
                    _layout.Message.Show(result.Message, result.IsServer ? InfoSeverity.Success : InfoSeverity.Warning);
                }
            }
            catch (BusinessException exception)
            {
                _layout.Fields.ShowError(nameof(ServerSource.ServerUrl), exception.Message);
            }
        };
        _browser.Click += (_, _) =>
        {
            if (_existing is { } source)
            {
                Ui.OpenExternal(source.ServerUrl + "/");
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
            if (_existing is { } source && await DeleteAsync(this, source, _layout.Message.Show))
            {
                Closed?.Invoke(F("„{0}“ wurde entfernt.", "“{0}” was removed.", source.Name));
            }
        };
        Content = _layout;
        // The table follows the library: a connection saved in its form, deleted in the tree, or read again in the background.
        Ui.WhileShown(this, () => SettingsService.Changed += OnSettingsChanged, () => SettingsService.Changed -= OnSettingsChanged, ShowChangedLibrary);
    }

    public Action<string?>? Closed { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    public TextBox UrlBox => _url;

    public TextBlock KindText => _kind;

    public TextBlock SignInText => _signInState;

    public DataTable<MatgateConnectionItem> Connections => _connections;

    /// <summary>The server shown (null: a new one).</summary>
    public ServerSource? Source => _existing;

    private MatgateAccount? Account => _existing?.Matgate;

    public void Load(Guid? sourceId)
    {
        _layout.Reset();
        _existing = sourceId is { } id ? ServerSources.Find(id) : null;
        _name.Text = _existing?.Name ?? "";
        _url.Text = _existing?.ServerUrl ?? "";
        var icon = _existing?.Kind == ServerSourceKind.Desk ? "share" : "server";
        _layout.SetHead(icon, _existing?.Name ?? T("Server hinzufügen", "Add server"),
            _existing is null ? T("MatGate-Server oder MatDesk – die App erkennt selbst, was er ist", "MatGate server or MatDesk – the app finds out by itself what it is") : $"{ServerSources.DisplayKind(_existing)} · {_existing.ServerUrl}");
        _layout.Delete.IsVisible = _existing is not null;
        var allowed = !AccessPolicy.IsConfigurationLocked && !AccessPolicy.IsMatgateDisabled;
        _layout.Save.IsEnabled = _check.IsEnabled = allowed;
        _signIn.IsEnabled = !AccessPolicy.IsMatgateDisabled && (allowed || _existing is not null);
        _browser.IsVisible = _existing is not null;
        _layout.Delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        var signedIn = _existing?.IsSignedIn == true;
        _signIn.Content = new IconLabel { Icon = signedIn ? "logout" : "login", Text = signedIn ? T("Abmelden", "Sign out") : T("Anmelden", "Sign in") };
        _kindRow.IsVisible = _existing is not null;
        _kind.Text = _existing is { } source
            ? source.Kind == ServerSourceKind.Matgate
                ? source.Desk is null
                    ? F("{0}: Verbindungen (Fernwartung erst ab 0.66)", "{0}: connections (remote support only from 0.66 on)", ServerSources.DisplayKind(source))
                    : F("{0}: Verbindungen und Fernwartung", "{0}: connections and remote support", ServerSources.DisplayKind(source))
                : F("{0}: Fernwartung", "{0}: remote support", ServerSources.DisplayKind(source))
            : "";
        _signInState.Text = _existing switch
        {
            { IsSignedIn: true } existing => F("Angemeldet als {0} ({1}) – dieser Computer heißt dort „{2}“.", "Signed in as {0} ({1}) – this computer is called “{2}” there.", existing.DisplayName, existing.UserName, Core.Infrastructure.AppInfo.MachineName),
            { IsPartlySignedIn: true } existing => ServersPage.PartsText(existing),
            _ => T("Nicht angemeldet.", "Not signed in."),
        };
        _connectionsTab.IsVisible = _existing?.HasLibrary == true;
        ShowLibrary();
    }

    /// <summary>"Anmelden" / "Abmelden" of the form: a new server is saved first (it needs to exist before it can sign in).</summary>
    public async Task SignInAsync()
    {
        if (await PersistAsync() is { } source)
        {
            (string Text, InfoSeverity Severity)? last = null;
            await SignInOrOutAsync(this, source, (text, severity) =>
            {
                last = (text, severity);
                _layout.Message.Show(text, severity);
            });
            Load(source.Id);
            if (last is { } message)
            {
                _layout.Message.Show(message.Text, message.Severity);
            }
        }
    }

    /// <summary>Signs in at every part (browser) or out of all of them, with the messages on <paramref name="show"/>.</summary>
    public static async Task SignInOrOutAsync(Control owner, ServerSource source, Action<string, InfoSeverity> show)
    {
        try
        {
            if (source.IsSignedIn)
            {
                if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Abmelden?", "Sign out?"),
                        F("Dieser Computer wird bei „{0}“ abgemeldet. Verbindungen über diesen Server und die Fernwartung gehen erst nach einer neuen Anmeldung wieder.", "This computer will be signed out of “{0}”. Connections via this server and remote support work again only after you sign in again.", source.Name),
                        T("Abmelden", "Sign out")))
                {
                    return;
                }

                await ServerSources.SignOutAsync(source.Id);
                show(F("Bei „{0}“ abgemeldet.", "Signed out of “{0}”.", source.Name), InfoSeverity.Success);
                return;
            }

            var signedIn = await ServerSources.SignInAsync(source.Id, Ui.OpenExternal, text => show(text, InfoSeverity.Info));
            var library = signedIn.Matgate is { } matgate ? MatgateService.Library(matgate.Id) : null;
            show(library is null
                ? F("Bei „{0}“ angemeldet als {1}.", "Signed in to “{0}” as {1}.", signedIn.Name, signedIn.UserName)
                : library.Connections.Count == 1
                    ? F("Bei „{0}“ angemeldet als {1}: 1 Verbindung.", "Signed in to “{0}” as {1}: 1 connection.", signedIn.Name, signedIn.UserName)
                    : F("Bei „{0}“ angemeldet als {1}: {2} Verbindungen.", "Signed in to “{0}” as {1}: {2} connections.", signedIn.Name, signedIn.UserName, library.Connections.Count), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
        }
    }

    public static async Task<bool> DeleteAsync(Control owner, ServerSource source, Action<string, InfoSeverity> show)
    {
        var through = source.Matgate is { } matgate ? LibraryService.Connections().Count(connection => connection.MatgateAccountId == matgate.Id) : 0;
        var desk = source.Desk is { } account ? LibraryService.Connections().Count(connection => connection.Protocol.IsDesk() && DeskServers.Resolve(connection.DeskAccountId, connection.DeskServerUrl)?.Id == account.Id) : 0;
        var message = F("„{0}“ wird von diesem Computer entfernt.", "“{0}” will be removed from this computer.", source.Name);
        if (through > 0)
        {
            message += F(" {0} Verbindung(en) verbinden danach wieder direkt.", " {0} connection(s) will then connect directly again.", through);
        }

        if (desk > 0)
        {
            message += F(" {0} Desk-Verbindung(en) bleiben in der Bibliothek, verbinden aber erst wieder, wenn der Server wieder eingerichtet ist.", " {0} desk connection(s) stay in the library but connect again only once the server is set up again.", desk);
        }

        message += source.IsPartlySignedIn ? T(" Dieser Computer meldet sich dort ab.", " This computer signs out there.") : T(" Auf dem Server selbst ändert sich nichts.", " Nothing changes on the server itself.");
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Server entfernen?", "Remove server?"), message, T("Entfernen", "Remove"), isDestructive: true))
        {
            return false;
        }

        try
        {
            await ServerSources.DeleteAsync(source.Id);
            show(F("„{0}“ wurde entfernt.", "“{0}” was removed.", source.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    /// <summary>Back from a connection in Matgate: the list as Matgate has it now, and what happened.</summary>
    public void ShowLibraryMessage(string text, InfoSeverity severity)
    {
        _existing = _existing is { } source ? ServerSources.Find(source.Id) : null;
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

    private bool ServerSourcesSameAddress(ServerSource source) =>
        string.Equals(source.ServerUrl.TrimEnd('/'), (_url.Text ?? "").Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    // Saves the form; null when a field is wrong. A new server is asked what it is first.
    private async Task<ServerSource?> PersistAsync()
    {
        if (_existing is not null && AccessPolicy.IsConfigurationLocked)
        {
            return _existing;
        }

        ServerSource? saved = null;
        _layout.Message.Show(T("Frage den Server, was er ist …", "Asking the server what it is …"), InfoSeverity.Info);
        var ok = await _layout.RunAsync(async () => saved = _existing is { } source
            ? await ServerSources.SaveAsync(source.Id, _name.Text ?? "", _url.Text ?? "")
            : await ServerSources.AddAsync(_name.Text ?? "", _url.Text ?? ""));
        if (!ok)
        {
            return null;
        }

        _layout.Message.Hide();
        _existing = saved;
        return saved;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(ShowChangedLibrary);

    private void ShowChangedLibrary()
    {
        if (_existing is { } source && ServerSources.Find(source.Id) is { HasLibrary: true, Matgate: { } account } now && !ReferenceEquals(MatgateService.Library(account.Id), _shownLibrary))
        {
            _existing = now;
            ShowLibrary();
        }
    }

    private void ShowLibrary()
    {
        var library = _shownLibrary = _existing is { HasLibrary: true, Matgate: { } account } ? MatgateService.Library(account.Id) : null;
        _connections.SetItems(library?.Connections ?? [], item => item.Id);
        _connections.EmptyText = library is null ? T("Noch nicht gelesen – „Aktualisieren“ holt die Verbindungen.", "Not read yet – “Refresh” fetches the connections.") : T("Der MatGate-Server gibt dir keine Verbindungen.", "The MatGate server gives you no connections.");
        _libraryState.Text = library is null
            ? ""
            : F("Was du auf dem MatGate-Server öffnen darfst. Zuletzt gelesen {0}.", "What you may open on the MatGate server. Last read {0}.", Formats.When(Account?.LibraryFetched));
        ApplyLibraryButtons();
    }

    private void ApplyLibraryButtons()
    {
        var item = _connections.SelectedItem;
        var library = _existing is { HasLibrary: true, Matgate: { } signedIn } ? MatgateService.Library(signedIn.Id) : null;
        _connect.IsEnabled = item?.ProtocolKind is not null && !(item.IsWatchOnly && item.ProtocolKind == ConnectionProtocol.Ssh);
        var isAgent = item?.ProtocolKind?.IsAgent() == true;
        _agent.Load(Account?.Id ?? Guid.Empty);
        _takeOver.IsVisible = !isAgent;
        _takeOver.IsEnabled = item is not null && !AccessPolicy.IsConfigurationLocked
            && (Account is not { } account || MatgateService.TakenOver(account.Id, item.Id) is null);
        _reload.IsEnabled = _existing?.HasLibrary == true;
        // What Matgate allows this user: create (own or shared), change ("Bearbeiten"), delete ("Verwalten").
        _newInMatgate.IsVisible = Account is { } current && MatgateService.CanCreate(current.Id);
        _duplicateInMatgate.IsVisible = _newInMatgate.IsVisible && !isAgent;
        _duplicateInMatgate.IsEnabled = item is { IsWatchOnly: false, ProtocolKind: not null };
        _editInMatgate.IsEnabled = item is not null && MatgateService.CanEdit(item);
        _editInMatgate.IsVisible = library?.Connections.Any(MatgateService.CanEdit) == true;
        _deleteInMatgate.IsEnabled = item is not null && MatgateService.CanDelete(item);
        _deleteInMatgate.IsVisible = library?.Connections.Any(MatgateService.CanDelete) == true;
    }

    private async Task ConnectAsync(MatgateConnectionItem item)
    {
        if (Account is not { } account)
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
        if (_existing is not { } source || Account is not { } account || _connections.SelectedItem is not { } item)
        {
            return;
        }

        try
        {
            var connection = MatgateService.TakeOver(account.Id, item.Id);
            _layout.Message.Show(F("„{0}“ steht jetzt in der eigenen Bibliothek und verbindet über „{1}“.", "“{0}” is now in your own library and connects via “{1}”.", connection.Name, source.Name), InfoSeverity.Success);
            ShowLibrary();
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task ReloadAsync()
    {
        if (_existing is not { } source || Account is not { } account)
        {
            return;
        }

        try
        {
            var library = await MatgateService.RefreshLibraryAsync(account.Id);
            _existing = ServerSources.Find(source.Id);
            ShowLibrary();
            _layout.Message.Show(library.Connections.Count == 1 ? T("1 Verbindung vom MatGate-Server.", "1 connection from the MatGate server.") : F("{0} Verbindungen vom MatGate-Server.", "{0} connections from the MatGate server.", library.Connections.Count), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
            Load(source.Id);
        }
    }
}
