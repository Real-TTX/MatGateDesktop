using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Matgate.Display;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;
using MatGate.Dialogs;

namespace MatGate.Sessions;

/// <summary>
/// One RDP or VNC session, as a tab right of the menu of the main window or in a <see cref="SessionWindow"/> of its own (<see cref="SessionHub"/>
/// puts it there and moves it between them; the session goes on). The engine is Matgate's (Mat.Remote, <see cref="ScreenBackends"/>); this
/// view is its <see cref="IScreenHost"/>: it draws the changed picture straight into a bitmap (no video detour as in the browser), shows the
/// remote pointer, asks for credentials, and sends mouse, wheel and keys in the same messages as Matgate's page. The resolution follows the
/// view ("auto"). A bar at the top: state, the status (SessionView.Status), Strg+Alt+Entf, Vollbild, Abdocken / Andocken, Trennen / Neu
/// verbinden; in full screen a bar at the top edge instead (SessionView.FullScreen). The clipboard goes both ways (SessionView.Clipboard).
/// </summary>
public sealed partial class SessionView : UserControl, IScreenHost, ISshHost
{
    private RemoteConnection _connection;
    private readonly Image _image = new() { Stretch = Stretch.Uniform, Focusable = true };
    private readonly Border _surface = new() { ClipToBounds = true, Focusable = true };
    private readonly TextBlock _state = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StatePill _pill = new();
    private readonly TextBlock _overlay = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, TextAlignment = TextAlignment.Center };
    private readonly Button _reconnect = Ui.Button("refresh", T("Neu verbinden", "Reconnect"), "MatButton.Primary");
    private readonly Border _overlayCard = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(28, 22), IsVisible = false };
    private readonly Button _secureAttention = Ui.Button("keyboard", T("Strg+Alt+Entf", "Ctrl+Alt+Del"));
    private readonly Button _fullScreen = Ui.Button("zoom-in", T("Vollbild", "Full screen"));
    private readonly Button _dock = new();
    private readonly Button _disconnect = Ui.Button("power", T("Trennen", "Disconnect"), "MatButton.Danger");
    private readonly DispatcherTimer _resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private int _resizeTries;
    private readonly Dictionary<PhysicalKey, uint> _keysDown = []; // with the sign (keysym) each went there with
    private readonly CommandKeys? _command;
    private bool _pasting;
    private bool _pasteReleased;
    private PhysicalKey _pasteKey;
    private bool _pasteKeyPressed;
    private WriteableBitmap? _bitmap;
    private IScreenBackend? _backend;
    private readonly TerminalView? _terminal;
    private readonly ISessionPanel? _panel;
    private ITerminalSession? _shell;
    private CancellationTokenSource? _run;
    private volatile bool _dirty;
    private int _drawPosted;
    private volatile int _wantedWidth;
    private volatile int _wantedHeight;
    private bool _isConnected;
    private bool _started;
    private bool _isDocked;
    private Border _barHost = new();

    /// <summary>Tests: the backend of a remote desktop instead of the engine's or Matgate's.</summary>
    internal static Func<RemoteConnection, IScreenHost, IScreenBackend>? BackendForTests { get; set; }

    /// <summary>Tests: whether Cmd works as Ctrl in a Windows session (a Mac's keyboard); null: this computer decides.</summary>
    internal static bool? CommandKeysForTests { get; set; }

    public SessionView(RemoteConnection connection)
    {
        _connection = connection;
        // A Mac in a Windows session: Cmd+C, V, X, A, Z, Y are Ctrl+… there (CommandKeys).
        _command = (CommandKeysForTests ?? OperatingSystem.IsMacOS()) && connection.Protocol == ConnectionProtocol.Rdp ? new CommandKeys() : null;
        this.Use(BackgroundProperty, "Mat.Surface");
        BuildDisplay();
        BuildMonitors();
        BuildAgent();

        _state.Text = Protocols.Address(connection);
        _state.Themed("MatText.Muted");
        _overlay.Themed("MatText.Muted");
        _reconnect.IsVisible = false;
        _reconnect.Click += (_, _) => Start();
        // The message of the session in the middle of the picture, and when it ended "Neu verbinden" right below it (as in Matgate).
        _reconnect.HorizontalAlignment = HorizontalAlignment.Center;
        _overlayCard.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border");
        _overlayCard.Child = new StackPanel { Spacing = 16, Children = { _overlay, _controlInstead, _localNetworkSettings, _reconnect } };
        _secureAttention.Click += (_, _) =>
        {
            _backend?.SecureAttention();
            _surface.Focus();
        };
        _secureAttention.IsVisible = TakesSecureAttention;
        _fullScreen.Click += (_, _) => ToggleFullScreen();
        _dock.Click += (_, _) => DockRequested?.Invoke(this, EventArgs.Empty);
        _disconnect.Click += (_, _) => Stop(T("Getrennt.", "Disconnected."));
        IsDocked = false;
        AutomationProperties.SetName(_surface, F("Bildschirm von {0}", "Screen of {0}", connection.Name));

        // The bar above the session (Matgate's session toolbar): state, name and the way it goes; Anzeige, Ton, Strg+Alt+Entf, Vollbild,
        // Abdocken, Trennen. Below it the status bar (SessionView.Status).
        var bar = new DockPanel { Margin = new Thickness(12, 7), LastChildFill = true };
        var buttons = new Border
        {
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new ActionBar { Children = { _requestControl, _modePill, _switchBox, _monitors, _agentMonitors, _display, _sound, _agentScreen, _agentFiles, _agentTerminal, _secureAttention, _fullScreen, _dock, _disconnect } },
        };
        var pill = new Border { Margin = new Thickness(0, 0, 12, 0), Child = _pill, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(Ui.Docked(buttons, Dock.Right));
        bar.Children.Add(Ui.Docked(pill, Dock.Left));
        bar.Children.Add(BuildTitle());
        // The buttons leave room for the name (at least a short piece of it) and the way: when that is short, they show only their icons.
        bar.SizeChanged += (_, _) => buttons.MaxWidth = Math.Max(0, bar.Bounds.Width - pill.Bounds.Width - pill.Margin.Left - pill.Margin.Right - TitleRoom() - buttons.Margin.Left);

        _surface.Background = Brushes.Black;
        if (connection.Kind == ConnectionKind.Terminal)
        {
            // SSH, a program of an agent: MatGate's own terminal instead of a picture; it handles its keys, mouse and clipboard itself.
            _terminal = new TerminalView();
            _terminal.Input += bytes => _shell?.Send(bytes);
            _terminal.GridChanged += (columns, rows) => _shell?.Resize(columns, rows);
            _terminal.Buffer.TitleChanged += title => Ui.Post(() => _state.Text = title.Length > 0 ? title : Protocols.Address(connection));
            _surface.Child = new Panel { Children = { _terminal, _overlayCard, BuildFullBar() } };
        }
        else if (connection.Kind == ConnectionKind.Screen)
        {
            _surface.Child = new Panel { Children = { _image, _perf, _overlayCard, _notice, BuildFullBar() } };
        }
        else
        {
            // Files, databases, websites: a panel of their own (it handles its keys and mouse itself).
            _panel = connection.Kind switch
            {
                ConnectionKind.Files => new FilesView(connection),
                ConnectionKind.Database => new DatabaseView(connection),
                _ => new WebPanel(connection),
            };
            _surface.Use(Border.BackgroundProperty, "Mat.Surface");
            if (_panel is WebPanel web)
            {
                web.TitleChanged += title => _state.Text = title.Length > 0 ? title : Protocols.Address(connection);
            }

            _surface.Child = new Panel { Children = { _panel.View, _overlayCard, BuildFullBar() } };
        }

        InitDesk();

        // What only a remote desktop has: Anzeige, Ton.
        _display.IsVisible = IsScreen && !IsDesk;
        _sound.IsVisible = _sound.IsVisible && IsScreen;

        var root = new DockPanel();
        _barHost = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) }.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border");
        root.Children.Add(Ui.Docked(_barHost, Dock.Top));
        root.Children.Add(Ui.Docked(BuildStatusBar(), Dock.Bottom));
        root.Children.Add(_surface);
        Content = root;

        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            if (IsMinimized)
            {
                _resizeTimer.Start(); // a size asked for just before minimizing goes once the window is back
                return;
            }

            if (!_isConnected && _run is { IsCancellationRequested: false } && ++_resizeTries < 150)
            {
                // The window changed (full screen, a span) while the session still connects: the size goes there once it is connected.
                _resizeTimer.Start();
                return;
            }

            _resizeTries = 0;
            if (_isConnected && _resolution == "auto")
            {
                _backend?.Resize(_wantedWidth, _wantedHeight);
            }
        };
        _surface.SizeChanged += (_, _) => RememberSize();

        _surface.PointerMoved += (_, e) => Pointer(e);
        _surface.PointerPressed += (_, e) =>
        {
            if (!IsScreen)
            {
                return;
            }

            _surface.Focus();
            Pointer(e);
            Button(e.GetCurrentPoint(_surface).Properties.PointerUpdateKind, true);
            e.Handled = true;
        };
        _surface.PointerReleased += (_, e) =>
        {
            if (!IsScreen)
            {
                return;
            }

            Pointer(e);
            Button(e.GetCurrentPoint(_surface).Properties.PointerUpdateKind, false);
            e.Handled = true;
        };
        _surface.PointerWheelChanged += (_, e) =>
        {
            if (!IsScreen)
            {
                return;
            }

            Pointer(e);
            Send(new JsonObject { ["t"] = "w", ["dy"] = (int)Math.Round(e.Delta.Y * 120), ["dx"] = (int)Math.Round(-e.Delta.X * 120) });
            e.Handled = true;
        };
        AddHandler(KeyDownEvent, (_, e) => Key(e, down: true), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => Key(e, down: false), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) => TypeText(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _surface.LostFocus += (_, _) => ReleaseAll();
        _surface.GotFocus += (_, _) => _ = SyncClipboardAsync();
        _clipWatch.Tick += (_, _) => WatchClipboard();
        DetachedFromVisualTree += (_, e) =>
        {
            _clipWatch.Stop();
            SettingsService.Changed -= SettingsChanged;
            if (e.Root is Window window)
            {
                window.Activated -= WindowActivated;
            }

            (e.Root as Avalonia.Interactivity.Interactive)?.RemoveHandler(PointerMovedEvent, WindowPointerMoved);
        };
        AttachedToVisualTree += (_, e) =>
        {
            _clipWatch.Start();
            SettingsService.Changed += SettingsChanged;
            ApplyOverlaySettings();
            if (e.Root is Window window)
            {
                window.Activated += WindowActivated;
            }

            // The full-screen bar follows the pointer anywhere in the window - also where the picture, the bar or a panel handles it.
            (e.Root as Avalonia.Interactivity.Interactive)?.AddHandler(PointerMovedEvent, WindowPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

            // The first time it is shown the session starts; moving between a tab and a window only shows it elsewhere.
            RememberSize();
            if (!_started)
            {
                _started = true;
                Start();
            }
        };
    }

    /// <summary>"Vollbild" or its key: the host shows the session in full screen (a tab goes into a window of its own for it).</summary>
    public event EventHandler? FullScreenRequested;

    /// <summary>"Abdocken" (in a tab) or "Andocken" (in a window): the hub moves the session.</summary>
    public event EventHandler? DockRequested;

    /// <summary>The state changed (connecting, connected, ended): tabs and the title bar follow.</summary>
    public event EventHandler? StateChanged;

    public RemoteConnection Connection => _connection;

    /// <summary>Shown as a tab of the main window (else in a window of its own): the button says "Abdocken" or "Andocken".</summary>
    public bool IsDocked
    {
        get => _isDocked;
        set
        {
            _isDocked = value;
            _dock.Content = new IconLabel { Icon = value ? "external" : "sidebar", Text = value ? T("Abdocken", "Undock") : T("Andocken", "Dock") };
            ToolTip.SetTip(_dock, value ? T("In einem eigenen Fenster zeigen", "Show in a window of its own") : T("Als Tab ins Hauptfenster", "As a tab in the main window"));
        }
    }

    /// <summary>The terminal of an SSH session (null for RDP / VNC).</summary>
    public TerminalView? Terminal => _terminal;

    /// <summary>The file manager, database browser or browser of a session that is none of picture or terminal (tests).</summary>
    internal ISessionPanel? Panel => _panel;

    /// <summary>A remote desktop (RDP, VNC, the screen of an agent): the picture takes the mouse and every key.</summary>
    private bool IsScreen => _terminal is null && _panel is null;

    /// <summary>The button "Abdocken" / "Andocken" (tests).</summary>
    public Button DockButton => _dock;

    public bool IsConnected => _isConnected;

    /// <summary>The card in the middle of the picture with the message and "Neu verbinden" (tests).</summary>
    internal Border MessageCard => _overlayCard;

    /// <summary>"Neu verbinden" (tests).</summary>
    internal Button ReconnectButton => _reconnect;

    /// <summary>The message in the middle of the picture (tests).</summary>
    internal string MessageText => _overlay.Text ?? "";

    public string StateText => _pill.Text;

    /// <summary>The engine has drawn a picture into the window (tests).</summary>
    public bool HasPicture => _bitmap is not null;

    /// <summary>The size of the picture in pixels (tests).</summary>
    public PixelSize PictureSize => _bitmap?.PixelSize ?? default;

    /// <summary>Asks (when the setting says so) before a connected session is closed; true: close it.</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!_isConnected || !SettingsService.Get().ConfirmCloseSession)
        {
            return true;
        }

        return await AskDisconnectAsync(Ui.WindowOf(this), [_connection]);
    }

    /// <summary>
    /// The question of "Trennen" for one session or several (closing the main window with "Anwendung ins Tray minimieren" off ends them all:
    /// SessionHub.ConfirmExitAsync); true: disconnect.
    /// </summary>
    internal static Task<bool> AskDisconnectAsync(Window? owner, IReadOnlyList<RemoteConnection> connections) => ConfirmDialog.AskAsync(owner,
        connections.Count == 1 ? T("Sitzung trennen?", "Disconnect session?") : T("Sitzungen trennen?", "Disconnect sessions?"),
        DisconnectText(connections), T("Trennen", "Disconnect"));

    /// <summary>
    /// The text of that question. What happens on the other side depends on the protocol: the programs of a desktop go on, a command of a
    /// terminal and a transfer end. Different kinds together: only the names.
    /// </summary>
    internal static string DisconnectText(IReadOnlyList<RemoteConnection> connections)
    {
        var text = connections.Count == 1
            ? F("Die Verbindung zu „{0}“ wird getrennt.", "The connection to “{0}” will be disconnected.", connections[0].Name)
            : F("Die Verbindungen zu {0} werden getrennt.", "The connections to {0} will be disconnected.", string.Join(", ", connections.Select(connection => F("„{0}“", "“{0}”", connection.Name))));
        var effects = connections.Select(connection => connection.Protocol switch
        {
            ConnectionProtocol.Rdp or ConnectionProtocol.Vnc => T("Die Programme dort laufen weiter.", "The programs there keep running."),
            ConnectionProtocol.Ssh => T("Laufende Befehle werden beendet.", "Running commands are ended."),
            _ when connection.Kind == ConnectionKind.Terminal => T("Die Programme dort laufen weiter.", "The programs there keep running."),
            _ when connection.Kind == ConnectionKind.Files => T("Laufende Übertragungen brechen ab.", "Running transfers are cancelled."),
            _ => "",
        }).Distinct().ToList();
        return effects is [{ Length: > 0 } effect] ? text + " " + effect : text;
    }

    /// <summary>Ends the session for good (its tab or window closes).</summary>
    public void Shutdown() => Stop(null);

    /// <summary>Puts the keyboard into the session.</summary>
    public void FocusScreen()
    {
        if (_panel is not null)
        {
            _panel.FocusPanel();
            return;
        }

        ((Control?)_terminal ?? _surface).Focus();
    }

    // ================================================================= life cycle

    private void Start()
    {
        _run?.Cancel();
        _run = new CancellationTokenSource();
        var token = _run.Token;
        _reconnect.IsVisible = false;
        _localNetworkSettings.IsVisible = false;
        ResetDesk(true);
        ShowState(T("Verbinde …", "Connecting…"), "refresh", Tone.Accent, F("Verbinde mit {0} …", "Connecting to {0}…", Protocols.Address(_connection)));
        _ = Task.Run(async () =>
        {
            // macOS: first through its "Lokales Netzwerk" (SessionView.LocalNetwork) - without it every direct connection there fails at once.
            if (!await WaitForLocalNetworkAsync(token))
            {
                return;
            }

            await (_panel is not null ? RunPanelAsync(token) : _terminal is null ? RunAsync(token) : RunSshAsync(token));
        }, token);
    }

    private async Task RunAsync(CancellationToken token)
    {
        var login = SessionTargets.LoginOf(_connection);
        IScreenBackend? backend = null;
        try
        {
            // Over several monitors of this computer when the connection (or the settings) say so - the window spans them (SessionHub).
            var monitors = await Dispatcher.UIThread.InvokeAsync(() => SessionDisplay.MonitorsFor(_connection, SessionHub.AvailableMonitors()));
            // "Stattdessen steuern": the one try after "Nur ansehen" was not possible controls (the connection stays as it is).
            var target = IsDesk && _deskForceControl ? _connection with { DeskViewOnly = false } : _connection;
            _deskForceControl = false;
            if (BackendForTests is null && (UltraLow.IsOffered(target) || IsAgent) && H264Codec.NeedsFetch)
            {
                Ui.Post(() => ShowState(T("Verbinde …", "Connecting…"), "refresh", Tone.Accent, T("Lade den Video-Decoder von Cisco …", "Loading the video decoder from Cisco…")));
            }

            backend = BackendForTests?.Invoke(target, this)
                ?? await SessionTargets.BackendAsync(target, login, _wantedWidth, _wantedHeight, this, token, monitors, IsDesk ? DeskCallbacks() : null);
            _backend = backend;
            await backend.ConnectAsync(token);
            LibraryService.MarkUsed(_connection.Id);
            _isConnected = true;
            backend.SoundEnabled(_soundOn);

            // The first picture is whatever the server drew while signing in: shown at once, not only after the next change.
            RequestDraw();
            Ui.Post(() =>
            {
                // A new connection knows nothing of what an earlier one had: this computer's clipboard goes there now.
                ResetClipboard();
                ShowState(T("Verbunden", "Connected"), "check", Tone.Success, null);
                if (backend is MatgateScreen { InputBlocked: true })
                {
                    ShowNotice(MatgateAgents.InputBlockedText, InfoSeverity.Warning);
                }

                StartStatus();
                _surface.Focus();
                _ = SyncClipboardAsync();
            });
            var reason = await backend.RunAsync(token);
            Ui.Post(() => Ended(reason is { Length: > 0 } ? F("Die Sitzung wurde beendet: {0}", "The session ended: {0}", SessionMessages.German(reason)) : T("Die Sitzung wurde beendet.", "The session ended.")));
        }
        catch (OperationCanceledException)
        {
            if (IsDesk && !token.IsCancellationRequested)
            {
                // The user gave up at the password question.
                Ui.Post(() => Ended(T("Abgebrochen.", "Canceled.")));
            }
        }
        catch (DeskDeniedException exception)
        {
            Log.Info($"Desk session {_connection.Id}: denied ({exception.Reason}).");
            Ui.Post(() => Denied(exception));
        }
        catch (Exception exception) when (exception is ScreenException or BusinessException or IOException or System.Net.Sockets.SocketException
                                              or System.Security.Authentication.AuthenticationException or InvalidOperationException)
        {
            Log.Warning($"Session {_connection.Id}: {exception.GetType().Name}: {exception.Message}");
            Ui.Post(() => Ended(exception is System.Net.Sockets.SocketException
                ? F("{0} ist nicht erreichbar ({1}).", "{0} is not reachable ({1}).", Protocols.Address(_connection), exception.Message)
                : SessionMessages.German(exception.Message)));
        }
        finally
        {
            _isConnected = false;
            if (backend is not null)
            {
                try
                {
                    await backend.DisposeAsync();
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    Log.Warning($"Session {_connection.Id}: closing: {exception.Message}");
                }
            }

            if (ReferenceEquals(_backend, backend))
            {
                _backend = null;
            }
        }
    }

    /// <summary>SSH: connect and sign in (<see cref="SshSession"/>), then the shell runs in the terminal until it ends; the same for a program of an agent (<see cref="AgentTerminal"/>).</summary>
    private async Task RunSshAsync(CancellationToken token)
    {
        var terminal = _terminal!;
        var (columns, rows) = await Dispatcher.UIThread.InvokeAsync(() => (terminal.Columns, terminal.Rows));
        ITerminalSession session = IsAgent ? new AgentTerminal(_connection) : new SshSession(_connection, this);
        session.Received += terminal.Receive;
        try
        {
            await session.ConnectAsync(columns, rows, token);
            _shell = session;
            _isConnected = true;
            Ui.Post(() =>
            {
                ShowState(T("Verbunden", "Connected"), "check", Tone.Success, null);
                session.Resize(terminal.Columns, terminal.Rows); // the tab may have changed its size while signing in
                terminal.Focus();
            });
            var reason = await session.RunAsync(token);
            Ui.Post(() => Ended(reason is { Length: > 0 } ? F("Die Sitzung wurde beendet: {0}", "The session ended: {0}", SessionMessages.German(reason)) : T("Die Sitzung wurde beendet.", "The session ended.")));
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
            {
                Ui.Post(() => Ended(T("Die Anmeldung wurde abgebrochen.", "The sign-in was canceled.")));
            }
        }
        catch (Exception exception) when (exception is BusinessException or IOException or System.Net.Sockets.SocketException
                                              or Renci.SshNet.Common.SshException or InvalidOperationException)
        {
            Log.Warning($"{(IsAgent ? "Agent" : "SSH")} {_connection.Id}: {exception.GetType().Name}: {exception.Message}");
            Ui.Post(() => Ended(SessionMessages.German(exception.Message)));
        }
        finally
        {
            _isConnected = false;
            if (ReferenceEquals(_shell, session))
            {
                _shell = null;
            }

            session.Received -= terminal.Receive;
            await session.DisposeAsync();
        }
    }

    async Task<SshAnswer?> ISshHost.AskAsync(string userName, string prompt, bool failed, bool canRemember)
    {
        string[] need = userName.Length == 0 ? ["username", "password"] : ["password"];
        var answer = await Dispatcher.UIThread.InvokeAsync(() => SignInDialog.AskAsync(Ui.WindowOf(this), _connection.Name, need, userName, "", failed, canRemember));
        return answer is null ? null : new SshAnswer(answer.UserName.Length > 0 ? answer.UserName : userName, answer.Password, answer.Remember);
    }

    async Task<bool> ISshHost.TrustHostKeyAsync(string host, int port, string algorithm, string fingerprint, KnownHost? previous)
    {
        var address = port == 22 ? host : $"{host}:{port}";
        return await Dispatcher.UIThread.InvokeAsync(() => previous is null
            ? ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Neuer SSH-Server", "New SSH server"),
                F("Diese App kennt {0} noch nicht. Der Server zeigt diesen Schlüssel:\n\n{1}\n{2}\n\nVergleiche ihn mit dem Schlüssel des Servers (ssh-keygen -lf). Wenn du ihm vertraust, merkt die App ihn sich.",
                    "This app does not know {0} yet. The server shows this key:\n\n{1}\n{2}\n\nCompare it with the server’s key (ssh-keygen -lf). If you trust it, the app remembers it.", address, algorithm, fingerprint),
                T("Vertrauen und verbinden", "Trust and connect"))
            : ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Der Schlüssel des Servers hat sich geändert", "The server’s key has changed"),
                F("{0} zeigt einen anderen Schlüssel als beim letzten Mal ({1:d}):\n\nvorher {2} {3}\njetzt {4} {5}\n\nWurde der Server neu eingerichtet, ist das in Ordnung. Sonst liest vielleicht jemand mit: dann nicht verbinden.",
                    "{0} shows a different key than last time ({1:d}):\n\nbefore {2} {3}\nnow {4} {5}\n\nIf the server was set up again, that is fine. Otherwise someone may be listening in: then do not connect.",
                    address, previous.TrustedAt.ToLocalTime(), previous.Algorithm, previous.Fingerprint, algorithm, fingerprint),
                T("Neuen Schlüssel annehmen", "Accept the new key"), isDestructive: true));
    }

    /// <summary>Files, databases, websites: the panel connects (asking to sign in when it must) and works until the session ends.</summary>
    private async Task RunPanelAsync(CancellationToken token)
    {
        var panel = _panel!;
        try
        {
            await panel.ConnectAsync(AskSignInAsync, token);
            _isConnected = true;
            Ui.Post(() =>
            {
                ShowState(T("Verbunden", "Connected"), "check", Tone.Success, null);
                panel.FocusPanel();
            });
            await Task.Delay(Timeout.Infinite, token);
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
            {
                Ui.Post(() => Ended(T("Die Anmeldung wurde abgebrochen.", "The sign-in was canceled.")));
            }
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Session {_connection.Id}: {exception.Message}");
            Ui.Post(() => Ended(exception.Message));
        }
        finally
        {
            _isConnected = false;
            Ui.Post(panel.Disconnect);
        }
    }

    private async Task<LoginAnswer?> AskSignInAsync(string userName, bool failed, bool canRemember)
    {
        string[] need = userName.Length == 0 ? ["username", "password"] : ["password"];
        if (_connection.Protocol.HasDomain())
        {
            need = [.. need, "domain"];
        }

        var answer = await Dispatcher.UIThread.InvokeAsync(() => Dialogs.SignInDialog.AskAsync(Ui.WindowOf(this), _connection.Name, need, userName, _connection.Domain, failed, canRemember));
        return answer is null ? null : new LoginAnswer(answer.UserName.Length > 0 ? answer.UserName : userName, answer.Password, answer.Remember, answer.Domain);
    }

    private void Stop(string? message)
    {
        ReleaseAll();
        _run?.Cancel();
        _isConnected = false;
        _localNetworkSettings.IsVisible = false;
        if (message is not null)
        {
            Ended(message);
        }
    }

    private void Ended(string message)
    {
        _isConnected = false;
        StopStatus();
        _audio.Stop();
        _fetching?.Cancel();
        _reconnect.IsVisible = true;
        ResetDesk(false);
        ShowState(T("Getrennt", "Disconnected"), "x-circle", Tone.Muted, message);
    }

    private void ShowState(string word, string icon, Tone tone, string? overlay)
    {
        _pill.Show(word, icon, tone);
        StateChanged?.Invoke(this, EventArgs.Empty);
        _overlay.Text = overlay ?? "";
        _overlay.IsVisible = overlay is not null;
        _overlayCard.IsVisible = overlay is not null || _reconnect.IsVisible;
        _image.Opacity = overlay is null ? 1 : 0.35;
        if (_terminal is not null)
        {
            _terminal.Opacity = overlay is null || _shell is not null ? 1 : 0.35;
        }

        if (_panel is not null)
        {
            _panel.View.Opacity = overlay is null ? 1 : 0.15;
        }
    }

    private void ToggleFullScreen()
    {
        FullScreenRequested?.Invoke(this, EventArgs.Empty);
        FocusScreen();
    }

    // ================================================================= picture

    private bool IsMinimized => TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized };

    private void RememberSize()
    {
        if (IsMinimized)
        {
            return; // the size of a minimized window is not what the remote desktop should get; restored, the size comes again
        }

        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _wantedWidth = Math.Max(640, (int)(_surface.Bounds.Width * scale)) & ~1;
        _wantedHeight = Math.Max(400, (int)(_surface.Bounds.Height * scale)) & ~1;
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    /// <summary>
    /// A part of the picture changed (any thread): one draw is posted to the UI thread at render priority; changes that arrive before it
    /// runs are drawn with it (no timer, no drawing while nothing changes).
    /// </summary>
    private void RequestDraw()
    {
        _dirty = true;
        if (Interlocked.Exchange(ref _drawPosted, 1) == 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref _drawPosted, 0);
                DrawIfDirty();
            }, DispatcherPriority.Render);
        }
    }

    private void DrawIfDirty()
    {
        Draws++;
        if (!_dirty || _backend is not { } backend)
        {
            return;
        }

        _dirty = false;
        try
        {
            // No picture yet (the desktop is still coming up): try again at the next tick - a quiet desktop sends no further change.
            if (!backend.WithFrame(CopyFrame))
            {
                Misses++;
                DispatcherTimer.RunOnce(RequestDraw, TimeSpan.FromMilliseconds(30));
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            LastDrawError = $"{exception.GetType().Name}: {exception.Message}";
            Log.Warning($"Session {_connection.Id}: the picture could not be drawn: {LastDrawError}");
        }
    }

    /// <summary>How often the picture was drawn (tests).</summary>
    public int Draws { get; private set; }

    /// <summary>How often a picture was wanted but the engine had none yet (tests).</summary>
    public int Misses { get; private set; }

    /// <summary>Why the last picture could not be drawn (tests, the log).</summary>
    public string? LastDrawError { get; private set; }

    /// <summary>
    /// Copies the engine's picture (BGRX, top-down) into the bitmap - the whole of it, or the one monitor shown here
    /// (SessionView.Monitors); a new size makes a new bitmap.
    /// </summary>
    private void CopyFrame(ReadOnlySpan<byte> bgrx, int stride, int desktopWidth, int desktopHeight)
    {
        _region = RegionOf(desktopWidth, desktopHeight);
        var (width, height) = (_region.Width, _region.Height);
        if (_bitmap is null || _bitmap.PixelSize.Width != width || _bitmap.PixelSize.Height != height)
        {
            _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Opaque);
            _image.Source = _bitmap;
        }

        using (var target = _bitmap.Lock())
        {
            var rowBytes = width * 4;
            for (var row = 0; row < height; row++)
            {
                var source = bgrx.Slice((_region.Y + row) * stride + _region.X * 4, rowBytes);
                unsafe
                {
                    fixed (byte* from = source)
                    {
                        Buffer.MemoryCopy(from, (byte*)target.Address + (long)row * target.RowBytes, target.RowBytes, rowBytes);
                    }
                }
            }
        }

        _image.InvalidateVisual();
        Interlocked.Increment(ref _frames);
    }

    void IScreenHost.Dirty(int x, int y, int width, int height) => RequestDraw();

    void IScreenHost.Cursor(int hotX, int hotY, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
        {
            return;
        }

        var pixels = rgba[..(width * height * 4)].ToArray();
        Ui.Post(() =>
        {
            try
            {
                var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
                using (var target = bitmap.Lock())
                {
                    for (var row = 0; row < height; row++)
                    {
                        Marshal.Copy(pixels, row * width * 4, target.Address + row * target.RowBytes, width * 4);
                    }
                }

                _surface.Cursor = new Cursor(bitmap, new PixelPoint(Math.Clamp(hotX, 0, width - 1), Math.Clamp(hotY, 0, height - 1)));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                _surface.Cursor = Avalonia.Input.Cursor.Default;
            }
        });
    }

    void IScreenHost.CursorHidden(bool hidden) =>
        Ui.Post(() => _surface.Cursor = hidden ? new Cursor(StandardCursorType.None) : Avalonia.Input.Cursor.Default);

    void IScreenHost.CursorDefault() => Ui.Post(() => _surface.Cursor = Avalonia.Input.Cursor.Default);

    void IScreenHost.Event(string op, JsonObject data, ReadOnlyMemory<byte> payload)
    {
        // The clipboard of the session (SessionView.Clipboard), the pointer and the monitors of an agent (SessionView.Agent); nothing else needs an answer here.
        if (op == "screen.clip")
        {
            RemoteClipboard(data, payload);
        }
        else if (op == "screen.cursor")
        {
            AgentCursor(data, payload);
        }
        else if (op == "screen.monitors")
        {
            Ui.Post(ShowAgentMonitors);
        }
        else if (op == "screen.clip.done")
        {
            var pasted = data["paste"] is JsonValue paste && paste.TryGetValue<bool>(out var flag) && flag;
            Ui.Post(() =>
            {
                ClipAnswered(taken: true);
                if (pasted)
                {
                    PressHeldControlAgain();
                }
            });
        }
    }

    void IScreenHost.Status(string state, string? message)
    {
        if (state == "clipfailed")
        {
            // Not taken: the next sync, focus or paste sends it again.
            Ui.Post(() =>
            {
                ClipAnswered(taken: false);
                ClipboardNote = message is { Length: > 0 } ? message : T("Die Zwischenablage kam nicht in der Sitzung an.", "The clipboard did not reach the session.");
                _state.Text = $"{ClipboardNote}";
            });
            return;
        }

        if (message is { Length: > 0 })
        {
            Ui.Post(() => _state.Text = $"{message}");
        }
    }

    async Task<ScreenCredentials?> IScreenHost.AskAsync(string[] need, string userName, string domain, bool failed, CancellationToken cancellationToken)
    {
        // A session on Matgate signs in there: what is typed goes to Matgate, nothing is kept here.
        var canRemember = _connection.CredentialId is not null && !AccessPolicy.ArePasswordsDisabled && !_connection.SessionOnMatgate;
        var answer = await Dispatcher.UIThread.InvokeAsync(() => SignInDialog.AskAsync(Ui.WindowOf(this), _connection.Name, need, userName, domain, failed, canRemember));
        if (answer is null)
        {
            return null;
        }

        if (answer.Remember && _connection.CredentialId is { } credentialId && answer.Password.Length > 0)
        {
            try
            {
                CredentialService.RememberPassword(credentialId, answer.Password);
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Password not kept: {exception.Message}");
            }
        }

        return new ScreenCredentials(answer.UserName, answer.Password, answer.Domain);
    }

    void IScreenHost.Audio(ReadOnlySpan<byte> pcm, int rate, int channels) => PlayAudio(pcm, rate, channels);

    (int Width, int Height) IScreenHost.WantedSize() => _resolution switch
    {
        "auto" => (_wantedWidth, _wantedHeight),
        _ when _resolution.Split('x') is [var w, var h] && int.TryParse(w, out var width) && int.TryParse(h, out var height) => (width, height),
        _ => (0, 0),
    };

    void IScreenHost.Log(string message) => Log.Info($"Session {_connection.Id}: {message}");

    // ================================================================= input

    /// <summary>Mouse and keys as the engine takes them, straight to the session (tests type into the remote desktop with it).</summary>
    internal void SendInput(JsonObject message) => Send(message);

    private void Send(JsonObject message)
    {
        if (_isConnected)
        {
            _backend?.Input(EngineJson(message));
        }
    }

    /// <summary>
    /// A message as the engine reads it: numbers as JSON numbers from a browser are (double). A number put in from C# stays the type it was
    /// made of, and the engine's reader would take an int for 0 - so every whole number goes in as a double.
    /// </summary>
    internal static JsonObject EngineJson(JsonObject message)
    {
        foreach (var name in message.Select(property => property.Key).ToList())
        {
            if (message[name] is JsonValue value)
            {
                if (value.TryGetValue<int>(out var whole))
                {
                    message[name] = (double)whole;
                }
                else if (value.TryGetValue<long>(out var large))
                {
                    message[name] = (double)large;
                }
                else if (value.TryGetValue<uint>(out var sign)) // the keysym: a VNC server gets only that of a key
                {
                    message[name] = (double)sign;
                }
            }
        }

        return message;
    }

    /// <summary>The pointer in the picture's pixels (the picture is fitted into the window, centred).</summary>
    private void Pointer(PointerEventArgs e)
    {
        if (_bitmap is null)
        {
            return;
        }

        var point = e.GetPosition(_surface);
        var (width, height) = (_bitmap.PixelSize.Width, _bitmap.PixelSize.Height);
        var scale = Math.Min(_surface.Bounds.Width / width, _surface.Bounds.Height / height);
        var offsetX = (_surface.Bounds.Width - width * scale) / 2;
        var offsetY = (_surface.Bounds.Height - height * scale) / 2;
        var x = Math.Clamp((int)((point.X - offsetX) / scale), 0, width - 1);
        var y = Math.Clamp((int)((point.Y - offsetY) / scale), 0, height - 1);
        Send(new JsonObject { ["t"] = "m", ["x"] = _region.X + x, ["y"] = _region.Y + y });
    }

    private void Button(PointerUpdateKind kind, bool down)
    {
        var button = kind switch
        {
            PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => 0,
            PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => 1,
            PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => 2,
            PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => 3,
            PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => 4,
            _ => -1,
        };
        if (button >= 0)
        {
            Send(new JsonObject { ["t"] = "b", ["b"] = button, ["d"] = down ? 1 : 0 });
        }
    }

    private void Key(KeyEventArgs e, bool down)
    {
        if (!_isConnected || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }

        // Ctrl+Alt+Enter (Windows) / Ctrl+Cmd+F (macOS): leave or enter full screen - the only key MatGate keeps for itself.
        if (down && ((e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                     || (e.Key == Avalonia.Input.Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Meta))))
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }

        if (!IsScreen)
        {
            return; // a terminal or panel reads its keys itself
        }

        if (down && SwitchKey(e))
        {
            e.Handled = true;
            return;
        }

        if (KeyMap.ScancodeOf(e.PhysicalKey).Scancode == 0 && KeyMap.KeysymOf(e.PhysicalKey, e.KeySymbol) == 0)
        {
            return;
        }

        e.Handled = true;

        // Ctrl+V (Cmd+V on a Mac), Shift+Insert: what was copied here goes over first and the session pastes it then (as Remote Desktop's
        // client and Matgate's web app do) - so a copy made a moment ago is what arrives, not the one before.
        if (down && PasteOf(e) is { } enginePastes)
        {
            if (!_pasting)
            {
                _ = PasteAsync(e.PhysicalKey, e.KeySymbol, e.KeyModifiers, enginePastes);
            }

            return;
        }

        // The paste key let go: while the paste runs it is let go there afterwards; when the engine pasted, its down never went there.
        if (_pasteKey != PhysicalKey.None && e.PhysicalKey == _pasteKey)
        {
            if (down)
            {
                _pasteKey = PhysicalKey.None;
            }
            else if (_pasting)
            {
                _pasteReleased = true;
                return;
            }
            else
            {
                var swallowed = !_pasteKeyPressed;
                _pasteKey = PhysicalKey.None;
                if (swallowed)
                {
                    return;
                }
            }
        }

        if (down && WaitsForText(e))
        {
            e.Handled = false; // text follows only a key that nobody took
            return;
        }

        PressKey(e.PhysicalKey, e.KeySymbol, down, e.KeyModifiers);
    }

    /// <summary>
    /// Whether a key pastes, and how: true - Ctrl+V, Cmd+V of a Mac in a Windows session - the engine presses Ctrl+V once the session has
    /// the clipboard; false - Shift+Insert - the key itself goes once the session answered. Null: no paste.
    /// </summary>
    private bool? PasteOf(KeyEventArgs e)
    {
        var modifiers = e.KeyModifiers;
        if (e.PhysicalKey == PhysicalKey.V && !modifiers.HasFlag(KeyModifiers.Alt)
            && ((modifiers.HasFlag(KeyModifiers.Control) && !modifiers.HasFlag(KeyModifiers.Meta)) || _command?.IsShortcut(PhysicalKey.V, modifiers) == true))
        {
            return true;
        }

        return e.PhysicalKey == PhysicalKey.Insert && modifiers == KeyModifiers.Shift ? false : null;
    }

    /// <summary>A paste in the session: the clipboard first, then the session pastes it - or, when nothing new was there, the key as it was.</summary>
    private async Task PasteAsync(PhysicalKey key, string? symbol, KeyModifiers modifiers, bool enginePastes)
    {
        _pasting = true;
        _pasteKey = key;
        _pasteKeyPressed = false;
        _pasteReleased = false;
        try
        {
            if (enginePastes)
            {
                if (await SyncClipboardAsync(paste: true))
                {
                    _command?.Consume();
                    return; // the engine presses Ctrl+V there once the session took it
                }
            }
            else
            {
                await SyncClipboardAsync(paste: false);
                await WaitForClipAnswerAsync();
            }

            _pasteKeyPressed = true;
            PressKey(key, symbol, down: true, modifiers);
            if (_pasteReleased)
            {
                PressKey(key, symbol, down: false, modifiers);
                _pasteKey = PhysicalKey.None;
            }
        }
        finally
        {
            _pasting = false;
        }
    }

    /// <summary>A key of this keyboard to the session: on a Mac in a Windows session through <see cref="CommandKeys"/>, else as it is.</summary>
    private void PressKey(PhysicalKey key, string? symbol, bool down, KeyModifiers modifiers)
    {
        if (_command is null)
        {
            SendKey(key, symbol, down);
            return;
        }

        foreach (var (physical, press) in _command.Translate(key, down, modifiers))
        {
            SendKey(physical, physical == key ? symbol : null, press);
        }
    }

    /// <summary>One key down or up, in the engine's message: the scancode (RDP) and the keysym (VNC).</summary>
    private void SendKey(PhysicalKey key, string? symbol, bool down)
    {
        var (scancode, extended) = KeyMap.ScancodeOf(key);
        var isDown = _keysDown.TryGetValue(key, out var pressed);
        if (!down && !isDown && TextFollowsKeys)
        {
            return; // the end of an accent and its letter: they went as text
        }

        // A repeat and the release go with the sign of the press: Shift or AltGr may be up by then, and Linux names no sign at a release.
        var keysym = pressed != 0 ? pressed : KeyMap.KeysymOf(key, symbol);
        if (scancode == 0 && keysym == 0)
        {
            return;
        }

        if (down)
        {
            _keysDown[key] = keysym;
        }
        else
        {
            _keysDown.Remove(key);
        }

        Send(new JsonObject
        {
            ["t"] = "k",
            ["s"] = scancode,
            ["e"] = extended ? 1 : 0,
            ["d"] = down ? 1 : 0,
            ["ks"] = keysym,
            ["ag"] = down && key == PhysicalKey.AltRight ? 1 : 0,
        });
    }

    /// <summary>
    /// The engine pressed Ctrl+V in the session and let Ctrl go there: a Ctrl still held here goes down again, so Ctrl+V once more pastes
    /// again instead of typing a "v".
    /// </summary>
    private void PressHeldControlAgain()
    {
        foreach (var held in new[] { PhysicalKey.ControlLeft, PhysicalKey.ControlRight }.Where(_keysDown.ContainsKey))
        {
            var (scancode, extended) = KeyMap.ScancodeOf(held);
            Send(new JsonObject { ["t"] = "k", ["s"] = scancode, ["e"] = extended ? 1 : 0, ["d"] = 1, ["ks"] = KeyMap.KeysymOf(held, null), ["ag"] = 0 });
        }
    }

    /// <summary>Nothing may stay pressed when the session loses the focus (Alt+Tab, a dialog, another tab).</summary>
    private void ReleaseAll()
    {
        _keysDown.Clear();
        _waitingKey = null;
        _command?.Reset();
        _pasteKey = PhysicalKey.None;
        Send(new JsonObject { ["t"] = "r" });
    }
}
