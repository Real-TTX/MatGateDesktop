using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;
using MatGate.Core.Platform;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate;

/// <summary>
/// The main window: Verbindungen, Ordner, Zugangsdaten, Server (with the pages of a desk server), Einstellungen and About in one window (DESK-03/04). Forms open on top of a
/// section and "Zurück" (or Esc) returns to where they were opened. Closing the window only hides it when "Anwendung ins Tray minimieren" is
/// on: MatGate keeps running in the tray / menu bar (sessions stay open); off, closing it ends MatGate (TrayBehavior). The menu is the library as a tree (<see cref="LibraryNav"/>: a folder shows its connections) with
/// the other sections below it. Keys: Ctrl/Cmd+0 Home, +1…4 the sections (2: the folder page), +, the settings, +B fold the menu, +N a new
/// connection, +F the search, Esc back.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly HomePage _home = new();
    private readonly ConnectionsPage _connections = new();
    private readonly Lazy<ServerConnectionsPage> _serverConnections = new(() => new ServerConnectionsPage());
    private readonly Lazy<FoldersPage> _folders = new(() => new FoldersPage());
    private readonly Lazy<CredentialsPage> _credentials = new(() => new CredentialsPage());
    private readonly Lazy<ServersPage> _servers = new(() => new ServersPage());
    private readonly Lazy<DeskViewPage> _deskView = new(() => new DeskViewPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly ConnectionForm _connectionForm = new();
    private readonly FolderForm _folderForm = new();
    private readonly CredentialForm _credentialForm = new();
    private readonly ServerForm _serverForm = new();
    private readonly MatgateConnectionForm _matgateConnectionForm = new();
    private readonly Stack<(Control Page, MatNavItem? Nav)> _history = new();
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly MatNavItem _navHome;
    private readonly MatNavItem _navConnections;
    private readonly MatNavItem _navCredentials;
    private readonly MatNavItem _navServers;
    private readonly MatNavItem _navSettings;
    private readonly Dictionary<SessionView, Button> _sessionTabs = [];
    private readonly Button _pageTab;
    private SessionView? _shownSession;
    private bool _newInBothForms;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        // where it was; outside the screens connected now centred in its default size, maximised again on its screen (MatDesktop)
        var defaults = new AppSettings();
        RestorePlacement(
            new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, MatWindowPlacement.ParseMode(settings.WindowMode)),
            new Size(defaults.WindowWidth, defaults.WindowHeight));

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        var command = Ui.CommandKey.Name;
        _navConnections = Sidebar.ConnectionsItem;
        _navConnections.Shortcut = $"{command}+1";
        _navHome = Sidebar.HomeItem;
        _navHome.Shortcut = $"{command}+0";
        _navHome.IsCurrent = true;
        _navCredentials = new MatNavItem("key", T("Zugangsdaten", "Credentials"), $"{command}+3");
        _navServers = new MatNavItem("server", T("Server", "Servers"), $"{command}+4");
        _navSettings = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Sidebar.Items.AddRange([_navCredentials, _navServers]);
        Sidebar.Settings = _navSettings;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.Tree.FolderChosen += (_, folderId) => ShowConnections(folderId);
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();
        TreeSplitter.DragDelta += (_, _) => TitleBar.BrandWidth = BodyGrid.ColumnDefinitions[0].ActualWidth;
        TreeSplitter.DragCompleted += (_, _) => SettingsService.Remember(current => current with { TreeWidth = BodyGrid.ColumnDefinitions[0].ActualWidth });
        PageHost.Content = _home;

        PlacementChanged += (_, placement) => SettingsService.Remember(current => current with
        {
            WindowX = placement.X,
            WindowY = placement.Y,
            WindowWidth = placement.Width,
            WindowHeight = placement.Height,
            WindowMode = placement.Mode.ToString(),
        });

        _connectionForm.Closed = message => Back(message, (text, severity) =>
        {
            if (PageHost.Content == _home)
            {
                _home.ShowMessage(text, severity);
            }
            else if (PageHost.Content is ServerConnectionsPage server)
            {
                server.ShowMessage(text, severity);
            }
            else
            {
                _connections.ShowMessage(text, severity);
            }
        });
        _connectionForm.KeepOnServer = account => KeepNewOn(account);
        _matgateConnectionForm.KeepHere = () => KeepNewOn(null);
        _folderForm.Closed = message => Back(message, (text, severity) => _folders.Value.ShowMessage(text, severity));
        _credentialForm.Closed = message => Back(message, (text, severity) => _credentials.Value.ShowMessage(text, severity));
        _serverForm.Closed = message => Back(message, ShowServerMessage);
        _matgateConnectionForm.Closed = message =>
        {
            // Saving waited for the server and the person went on to another page meanwhile: that one stays, only the message comes.
            if (PageHost.Content == _matgateConnectionForm)
            {
                GoBack();
            }
            else
            {
                // It is done: "Zurück" must not lead into it again (a new connection would be created twice).
                var kept = _history.Where(entry => entry.Page != _matgateConnectionForm).Reverse().ToList();
                _history.Clear();
                kept.ForEach(_history.Push);
            }

            if (message is not null)
            {
                ShowConnectionMessage(message, InfoSeverity.Success);
            }
        };
        _matgateConnectionForm.Reported = ShowConnectionMessage;

        SessionStatus.Click += (_, _) =>
        {
            if (SessionHub.OpenSessions.FirstOrDefault() is { } first)
            {
                SessionHub.Show(first);
            }
        };
        _pageTab = PageTab();
        Tabs.Children.Add(_pageTab);
        SessionHub.Main = this;
        SessionHub.Changed += (_, _) => Ui.Post(RefreshSessions);
        Closed += (_, _) =>
        {
            if (SessionHub.Main == this)
            {
                SessionHub.Main = null;
            }
        };
        _sessionTimer.Tick += (_, _) => RefreshSessions();
        _sessionTimer.Start();

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        CloudSyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        SettingsService.Changed += (_, _) => Ui.Post(() =>
        {
            RefreshCloudStatus();
            ApplyMenuWidth();
        });
        ApplySidebar();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public TextBlock CloudText { get; private set; } = null!;

    public HomePage HomePage => _home;

    public ConnectionsPage ConnectionsPage => _connections;

    public ServerConnectionsPage ServerConnectionsPage => _serverConnections.Value;

    public FoldersPage FoldersPage => _folders.Value;

    public CredentialsPage CredentialsPage => _credentials.Value;

    public ServersPage ServersPage => _servers.Value;

    public DeskViewPage DeskViewPage => _deskView.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public ConnectionForm ConnectionForm => _connectionForm;

    public FolderForm FolderForm => _folderForm;

    public CredentialForm CredentialForm => _credentialForm;

    public ServerForm ServerForm => _serverForm;


    public MatgateConnectionForm MatgateConnectionForm => _matgateConnectionForm;

    public object? CurrentPage => PageHost.Content;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>The library as a tree, the upper part of the menu.</summary>
    public ConnectionTree LibraryTree => Sidebar.Tree;

    public LibraryNav Menu => Sidebar;

    /// <summary>
    /// Maximized, the window with its own title bar reaches past the screen by the frame Windows hides (8 pixels on every side): the
    /// content keeps that much away, else the caption buttons and the session's status bar at the bottom are cut off.
    /// (MatDesktop's MatWindow should do this itself - a copy here, so it is done in the app.)
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty)
        {
            Padding = WindowState == WindowState.Maximized ? OffScreenMargin : default;
        }
    }

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------------- sections

    /// <summary>"Home": open sessions, favourites, used last (Ctrl/Cmd+0).</summary>
    public void ShowHome() => ShowSection(_navHome, _home);

    /// <summary>"Alle Verbindungen", or the connections of one folder (the folder is the chosen one in the tree).</summary>
    public void ShowConnections(Guid? folderId = null)
    {
        if (folderId is not { } folder)
        {
            ShowSection(_navConnections, _connections);
            _connections.ShowAll();
            return;
        }

        ShowSection(null, _connections);
        _connections.ShowFolder(folder);
        Sidebar.Tree.Choose(folder);
    }

    /// <summary>The connections of a MatGate server, or of one of its folders ("Kunden/Müller GmbH"): the page of the server's nodes in the tree.</summary>
    public void ShowServerConnections(Guid accountId, string folder = "")
    {
        ShowSection(null, _serverConnections.Value);
        _serverConnections.Value.Load(accountId, folder);
        Sidebar.Tree.ChooseServer(accountId, folder);
    }

    /// <summary>The folder page (Ctrl/Cmd+2; the folders live in the tree of the menu).</summary>
    public void ShowFolders() => ShowSection(null, _folders.Value);

    public void ShowCredentials() => ShowSection(_navCredentials, _credentials.Value);

    public void ShowServers() => ShowSection(_navServers, _servers.Value);

    public void ShowSettings(string? tab = null)
    {
        ShowSection(_navSettings, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowSection(null, _about.Value);

    // ---------------------------------------------------------------------------------------------------------------- pages on top

    /// <summary>The form of a connection (null: a new one, in <paramref name="folderId"/>), on top of the page shown now.</summary>
    public void ShowConnectionForm(Guid? connectionId, Guid? folderId = null)
    {
        _newInBothForms = false;
        _connectionForm.Load(connectionId, folderId);
        Push(_connectionForm);
        if (connectionId is { } id)
        {
            Sidebar.Tree.Reveal(id);
        }
    }

    public void ShowFolderForm(Guid? folderId, Guid? parentId = null)
    {
        _folderForm.Load(folderId, parentId);
        Push(_folderForm);
    }

    public void ShowCredentialForm(Guid? credentialId)
    {
        _credentialForm.Load(credentialId);
        Push(_credentialForm);
    }

    /// <summary>The form of a server (null: "Server hinzufügen"); the tree chooses the server.</summary>
    public void ShowServerForm(Guid? sourceId)
    {
        _serverForm.Load(sourceId);
        Push(_serverForm);
    }

    /// <summary>A page of a desk server (Neue Verbindung, Warteschlange, Meine Computer, Einladungen), chosen in the tree of the menu.</summary>
    public void ShowDeskView(Guid sourceId, DeskView view)
    {
        _deskView.Value.Load(sourceId, view);
        ShowSection(null, _deskView.Value);
        Sidebar.Tree.ChooseDeskView(ServerSources.Find(sourceId)?.Id ?? sourceId, view);
    }

    /// <summary>A connection IN a Matgate (null: a new one there, in <paramref name="folder"/>).</summary>
    public void ShowMatgateConnectionForm(Guid accountId, Guid? matgateConnectionId, string folder = "")
    {
        _newInBothForms = false;
        _matgateConnectionForm.Load(accountId, matgateConnectionId, folder);
        Push(_matgateConnectionForm);
        if (matgateConnectionId is { } id && MatgateService.FindConnection(accountId, id) is { } item)
        {
            Sidebar.Tree.ChooseServer(accountId, item.Folder, id);
        }
    }

    /// <summary>The form of a new connection on the server, filled in like <paramref name="item"/>.</summary>
    public void DuplicateOnServer(Guid accountId, MatgateConnectionItem item)
    {
        _newInBothForms = false;
        _matgateConnectionForm.LoadCopy(accountId, item);
        Push(_matgateConnectionForm);
    }

    /// <summary>
    /// The place to keep a new connection was changed: the other form comes in the place of this one with what was typed. Each form keeps what only it
    /// has (tags, password …) until the person comes back to it or leaves.
    /// </summary>
    private void KeepNewOn(Guid? accountId)
    {
        if (accountId is { } account)
        {
            if (_newInBothForms)
            {
                _matgateConnectionForm.UseAccount(account);
            }
            else
            {
                _matgateConnectionForm.Load(account, null);
            }

            _matgateConnectionForm.Take(_connectionForm.Typed());
            PageHost.Content = _matgateConnectionForm;
        }
        else
        {
            if (!_newInBothForms)
            {
                _connectionForm.Load(null);
            }

            _connectionForm.Take(_matgateConnectionForm.Typed());
            PageHost.Content = _connectionForm;
        }

        _newInBothForms = true;
        ShowPage();
    }

    /// <summary>Back to the page a form was opened from (the start page when there is none).</summary>
    public void GoBack()
    {
        if (_history.Count == 0)
        {
            ShowHome();
            return;
        }

        var (page, nav) = _history.Pop();
        Sidebar.Select(nav);
        PageHost.Content = page;
        ShowPage();
        ForgetSecretsOfLeftForms();
    }

    /// <summary>What happened to a connection of a server, on the page shown now. An error that has no place there comes as a notification.</summary>
    private void ShowConnectionMessage(string text, InfoSeverity severity)
    {
        switch (_shownSession is null ? PageHost.Content : null)
        {
            case ServerForm form:
                form.ShowLibraryMessage(text, severity);
                break;
            case ServerConnectionsPage page:
                page.ShowMessage(text, severity);
                break;
            case HomePage home:
                home.ShowMessage(text, severity);
                break;
            case ConnectionsPage page:
                page.ShowMessage(text, severity);
                break;
            case MatgateConnectionForm form:
                form.Layout.Message.Show(text, severity);
                break;
            default:
                if (severity == InfoSeverity.Error)
                {
                    MatDesktop.MatNotification.Show("MatGate", text, isWarning: true);
                }

                break;
        }
    }

    // A password or key that was typed does not wait in a form nobody can come back to.
    private void ForgetSecretsOfLeftForms()
    {
        bool IsLeft(Control form) => PageHost.Content != form && _history.All(entry => entry.Page != form);
        if (IsLeft(_connectionForm) && IsLeft(_matgateConnectionForm))
        {
            _connectionForm.ForgetSecrets();
            _matgateConnectionForm.ForgetSecrets();
        }
    }

    // A message of the server form goes where it came back to: the servers page, else the connections.
    private void ShowServerMessage(string text, InfoSeverity severity)
    {
        if (PageHost.Content == _servers.Value)
        {
            _servers.Value.ShowMessage(text, severity);
        }
        else if (PageHost.Content == _deskView.Value)
        {
            _deskView.Value.ShowMessage(text, severity);
        }
        else if (PageHost.Content == _connections)
        {
            _connections.ShowMessage(text, severity);
        }
    }

    private void Back(string? message, Action<string, InfoSeverity> show)
    {
        GoBack();
        if (message is not null)
        {
            show(message, InfoSeverity.Success);
        }
    }

    private void ShowSection(MatNavItem? nav, Control page)
    {
        _history.Clear();
        Sidebar.Select(nav);
        PageHost.Content = page;
        ShowPage();
        ForgetSecretsOfLeftForms();
    }

    private void Push(Control page)
    {
        if (PageHost.Content is Control current && current != page)
        {
            _history.Push((current, Sidebar.Current));
        }

        PageHost.Content = page;
        ShowPage();
    }

    // ---------------------------------------------------------------------------------------------------------------- session tabs

    /// <summary>The session shown now (its tab is the chosen one), or null: the page.</summary>
    public SessionView? ShownSession => _shownSession;

    /// <summary>The tabs above the page: the page first, then one per docked session (tests).</summary>
    public IReadOnlyList<Button> SessionTabs => [.. Tabs.Children.OfType<Button>()];

    /// <summary>A session comes as a tab right of the menu (<see cref="SessionHub"/>) and is shown.</summary>
    public void AddSessionTab(SessionView view)
    {
        if (_sessionTabs.ContainsKey(view))
        {
            ShowSession(view);
            return;
        }

        view.IsVisible = false;
        Body.Children.Add(view);
        var tab = SessionTab(view);
        _sessionTabs[view] = tab;
        Tabs.Children.Add(tab);
        view.StateChanged += OnSessionStateChanged;
        ShowSession(view);
    }

    /// <summary>A session leaves its tab (closed, or into a window of its own).</summary>
    public void RemoveSessionTab(SessionView view)
    {
        if (!_sessionTabs.Remove(view, out var tab))
        {
            return;
        }

        view.StateChanged -= OnSessionStateChanged;
        Tabs.Children.Remove(tab);
        Body.Children.Remove(view);
        if (_shownSession == view)
        {
            ShowPage();
        }
        else
        {
            RefreshTabs();
        }
    }

    /// <summary>Shows a docked session (its tab chosen); the keyboard goes into it.</summary>
    public void ShowSession(SessionView view)
    {
        if (!_sessionTabs.ContainsKey(view))
        {
            return;
        }

        _shownSession = view;
        PageHost.IsVisible = false;
        foreach (var each in _sessionTabs.Keys)
        {
            each.IsVisible = each == view;
        }

        RefreshTabs();
        Dispatcher.UIThread.Post(view.FocusScreen);
    }

    /// <summary>Shows the page again (the first tab); the sessions go on behind it.</summary>
    public void ShowPage()
    {
        _shownSession = null;
        PageHost.IsVisible = true;
        foreach (var each in _sessionTabs.Keys)
        {
            each.IsVisible = false;
        }

        RefreshTabs();
    }

    private void OnSessionStateChanged(object? sender, EventArgs e) => Ui.Post(RefreshTabs);

    /// <summary>The strip shows only while sessions are docked; the chosen tab carries the tint of the accent.</summary>
    private void RefreshTabs()
    {
        TabStrip.IsVisible = _sessionTabs.Count > 0;
        Mark(_pageTab, _shownSession is null);
        foreach (var (view, tab) in _sessionTabs)
        {
            Mark(tab, view == _shownSession);
            var tabParts = (TabParts)tab.Tag!;
            tabParts.Dot.Use(Shape.FillProperty, view.IsConnected ? "Mat.Success" : "Mat.TextFaint");

            // A desk session goes outward and is in a mode: the tab says which ("Sie sehen" with an eye, "Sie steuern" with the arrow out).
            var direction = view.DirectionText;
            var watching = view.DeskMode == Mat.Remote.Contracts.Desk.DeskModes.View;
            tabParts.Direction.IsVisible = direction is not null;
            tabParts.Direction.Icon = watching ? "eye" : "arrow-right";
            tabParts.Direction.Use(MatIcon.ForegroundProperty, watching ? "Mat.WarningText" : "Mat.SuccessText");
            ToolTip.SetTip(tab, $"{direction ?? view.Connection.Name} – {view.StateText}");
        }

        static void Mark(Button tab, bool chosen)
        {
            if (chosen)
            {
                tab.Use(BackgroundProperty, "Mat.AccentSoft");
            }
            else
            {
                tab.ClearValue(BackgroundProperty);
            }

            tab.FontWeight = chosen ? FontWeight.SemiBold : FontWeight.Normal;
        }
    }

    /// <summary>The tab of the page: what the menu shows.</summary>
    private Button PageTab()
    {
        var tab = new Button { Padding = new Thickness(10, 6), Content = new IconLabel { Icon = "home", Text = T("Übersicht", "Overview") } }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(tab, T("Übersicht", "Overview"));
        tab.Click += (_, _) => ShowPage();
        return tab;
    }

    /// <summary>What a session's tab keeps to change later: the dot (connected or not) and the mark of a desk session's direction and mode.</summary>
    private sealed record TabParts(Ellipse Dot, MatIcon Direction);

    /// <summary>A tab of a session: protocol, name, a dot for connected, the X that closes it (also the middle mouse button).</summary>
    private Button SessionTab(SessionView view)
    {
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Padding = new Thickness(3), Content = new MatIcon { Icon = "x", Size = 12 } }.Themed("MatButton.Icon");
        AutomationProperties.SetName(close, F("{0} schließen", "Close {0}", view.Connection.Name));
        ToolTip.SetTip(close, T("Sitzung schließen", "Close session"));
        close.Click += async (_, e) =>
        {
            e.Handled = true;
            await SessionHub.CloseAsync(view);
        };

        var direction = new MatIcon { Icon = "arrow-right", Size = 14, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new KindSign(view.Connection.Protocol, 18),
                new TextBlock { Text = view.Connection.Name, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                direction,
                dot,
                close,
            },
        };
        var tab = new Button { Padding = new Thickness(10, 4, 4, 4), Content = content, Tag = new TabParts(dot, direction) }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(tab, view.Connection.Name);
        tab.Click += (_, _) => ShowSession(view);
        tab.PointerReleased += async (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Middle)
            {
                e.Handled = true;
                await SessionHub.CloseAsync(view);
            }
        };
        return tab;
    }

    /// <summary>The person closes the window. Not so when MatGate ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: MatGate keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off:
        // then it ends.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end MatGate ("Anwendung ins Tray minimieren" is off); App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>
    /// The X, Alt+F4 and Cmd+W: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well, unless a session
    /// is in a window of its own), else MatGate ends with its sessions, like "Beenden" – with connected sessions and "Vor dem Schließen fragen"
    /// on only after asking once (ExitAfterAskingAsync).
    /// </summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            _ = ExitAfterAskingAsync();
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: SessionHub.Windows.Any());
    }

    private bool _askingToExit;

    /// <summary>
    /// Closing ends MatGate: with connected sessions and "Vor dem Schließen fragen" on it asks once (SessionHub.ConfirmExitAsync, the question
    /// of "Trennen"); "Abbrechen" leaves everything open. A second close while it asks does not ask again.
    /// </summary>
    private async Task ExitAfterAskingAsync()
    {
        if (_askingToExit)
        {
            return;
        }

        _askingToExit = true;
        try
        {
            if (await SessionHub.ConfirmExitAsync(this))
            {
                ExitRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _askingToExit = false;
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // A session shown in its tab gets every key (Ctrl+1, Esc … belong to the remote computer then).
        if (_shownSession is { } session && session.IsKeyboardFocusWithin)
        {
            return;
        }

        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        switch (e.Key)
        {
            case Key.D0 when withCommand:
                e.Handled = true;
                ShowHome();
                break;
            case Key.D1 when withCommand:
                e.Handled = true;
                ShowConnections();
                break;
            case Key.D2 when withCommand:
                e.Handled = true;
                ShowFolders();
                break;
            case Key.D3 when withCommand:
                e.Handled = true;
                ShowCredentials();
                break;
            case Key.D4 when withCommand:
                e.Handled = true;
                ShowServers();
                break;
            case Key.OemComma when withCommand:
                e.Handled = true;
                ShowSettings();
                break;
            case Key.B when withCommand:
                e.Handled = true;
                ToggleSidebar();
                break;
            case Key.N when withCommand && !AccessPolicy.IsConfigurationLocked:
                e.Handled = true;
                ShowConnectionForm(null);
                break;
            case Key.F when withCommand && PageHost.Content == _connections:
                e.Handled = true;
                _connections.SearchBox.Focus();
                break;
            case Key.F when withCommand && PageHost.Content == _home:
                e.Handled = true;
                _home.SearchBox.Focus();
                break;
            case Key.F when withCommand && PageHost.Content is ServerConnectionsPage server:
                e.Handled = true;
                server.SearchBox.Focus();
                break;
            case Key.Escape when OwnedWindows.Count == 0 && (_history.Count > 0 || PageHost.Content != _home && PageHost.Content != _connections && PageHost.Content is not Pages.ServerConnectionsPage):
                e.Handled = true;
                GoBack();
                break;
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        if (item == _navSettings)
        {
            ShowSettings();
        }
        else if (item == _navCredentials)
        {
            ShowCredentials();
        }
        else if (item == _navServers)
        {
            ShowServers();
        }
        else if (item == _navHome)
        {
            ShowHome();
        }
        else
        {
            ShowConnections();
        }
    }

    /// <summary>The open sessions in the middle of the title bar ("2 Sitzungen offen").</summary>
    private void RefreshSessions()
    {
        var open = SessionHub.OpenSessions;
        SessionStatus.IsVisible = open.Count > 0;
        if (open.Count == 0)
        {
            return;
        }

        SessionText.Text = open.Count == 1 ? $"{open[0].Connection.Name} · {open[0].StateText}" : F("{0} Sitzungen offen", "{0} sessions open", open.Count);
        SessionSign.Content = open.Count == 1 ? new KindSign(open[0].Connection.Protocol, 18) : new MatIcon { Icon = "layers", Size = 16 };
        ToolTip.SetTip(SessionStatus, string.Join("\n", open.Select(view => $"{view.Connection.Name} – {view.StateText}")));
    }

    /// <summary>The cloud state at the foot of the menu (above the version); a waiting update is MatNav's own link.</summary>
    private void AddToMenuFoot()
    {
        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, CloudDot } }, CloudText },
            },
        }.Themed("MatButton.Ghost");
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 10), Children = { CloudStatus } };
    }

    /// <summary>The width of the menu: the remembered one while it is open (the splitter at its edge changes it), the rail folded; the brand of the title bar follows.</summary>
    private void ApplyMenuWidth()
    {
        var folded = IsSidebarCollapsed;
        var width = folded ? LibraryNav.RailWidth : SettingsService.Get().TreeWidth;
        var column = BodyGrid.ColumnDefinitions[0];
        column.MinWidth = folded ? LibraryNav.RailWidth : SettingsService.TreeMinWidth;
        column.MaxWidth = folded ? LibraryNav.RailWidth : SettingsService.TreeMaxWidth;
        column.Width = new GridLength(width);
        TreeSplitter.IsVisible = !folded;
        TitleBar.BrandWidth = width;
        TitleBar.IsNameVisible = !folded || OperatingSystem.IsMacOS();
    }

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        ApplyMenuWidth();
        CloudText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = CloudSyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Abgeglichen · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Gleiche ab …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("MatCloud nicht erreichbar", "MatCloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("MatCloud verbunden", "MatCloud connected"), "Mat.Success") : (T("Mit MatCloud verbinden", "Connect to MatCloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1:HH:mm:ss})", "{0} (last at {1:T})", status.Message, last.ToLocalTime()) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}
