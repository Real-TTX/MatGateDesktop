using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Matgate.Display;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Sessions;

/// <summary>
/// A remote desktop and the monitors of this computer, while the session runs:
/// <list type="bullet">
/// <item><b>"Monitore"</b> (the bar above the session and the full-screen bar, RDP with the engine here, from two monitors on): this computer's
/// monitors as a small picture to click (<see cref="MonitorSketch"/>). "Übernehmen" puts the session over the chosen ones, "Im Fenster" back
/// to one monitor in its tab or window (<see cref="SessionHub.UseMonitors"/>); the choice stays with the connection. The server follows at
/// once (<see cref="IScreenMonitors"/>); one that does not do that while a session runs gets a new connection.</item>
/// <item><b>The switcher</b> (tab and window): a desktop over several monitors shown there is one monitor at a time or all of them, as in
/// MatDesk; "Nächster Monitor" and Strg+Alt+Umschalt+→/←. The server is not asked - only the part of the picture shown here changes.</item>
/// </list>
/// </summary>
public sealed partial class SessionView
{
    /// <summary>The switcher shows the whole desktop.</summary>
    internal const int AllMonitors = -1;

    private readonly Button _monitors = new();
    private readonly Button _fullMonitors = WindowButton("monitor", T("Monitore", "Monitors"), () => { });
    private readonly MonitorSketch _sketch = new();
    private readonly TextBlock _sketchNote = Ui.Colored(T("Die gewählten Monitore müssen aneinandergrenzen.", "The selected monitors must be next to each other."), "Mat.TextMuted", 12);
    private readonly Button _useMonitors = Ui.Button("check", T("Übernehmen", "Apply"), "MatButton.Primary");
    private readonly Button _allMonitors = Ui.Button("monitor", T("Alle", "All"));
    private readonly Button _noMonitors = Ui.Button("sidebar", T("Im Fenster", "In the window"));
    private readonly StackPanel _switchBox = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly Button _switch = new();
    private readonly Button _switchNext = new();
    private IReadOnlyList<ScreenMonitor> _layout = [];
    private int _shownMonitor = AllMonitors;
    private PixelRect _region;
    private Screens? _screens;

    /// <summary>"Monitore" of the bar, its picture of this computer's monitors and its buttons (tests).</summary>
    internal (Button Button, MonitorSketch Sketch, Button Apply, Button All, Button Window) MonitorPicker => (_monitors, _sketch, _useMonitors, _allMonitors, _noMonitors);

    /// <summary>The switcher of the bar (tests).</summary>
    internal (Control Box, Button Menu, Button Next) MonitorSwitch => (_switchBox, _switch, _switchNext);

    /// <summary>The monitor of the desktop shown here, <see cref="AllMonitors"/> for the whole desktop (tests).</summary>
    internal int ShownMonitor => _shownMonitor;

    /// <summary>The part of the desktop's picture shown, in its pixels (tests).</summary>
    internal PixelRect ShownRegion => _region;

    /// <summary>The desktop can lie over this computer's monitors: RDP with the engine here.</summary>
    private bool TakesMonitors => _connection.Protocol == ConnectionProtocol.Rdp && !(_connection.Via == ConnectVia.Matgate && _connection.SessionOnMatgate);

    // ================================================================= building

    private void BuildMonitors()
    {
        _monitors.Content = new IconLabel { Icon = "monitor", Text = T("Monitore", "Monitors") };
        ToolTip.SetTip(_monitors, T("Diese Sitzung über mehrere Monitore legen", "Put this session across several monitors"));
        _monitors.Flyout = new Flyout { Content = BuildMonitorPanel(), Placement = PlacementMode.BottomEdgeAlignedRight };
        _monitors.Flyout.Opened += (_, _) => ShowMonitorChoice();
        _monitors.IsVisible = false;
        _fullMonitors.Click += (_, _) => ShowFromBar(_monitors.Flyout);
        _fullMonitors.IsVisible = false;

        _switch.Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        _switchNext.Content = new IconLabel { Icon = "chevron-right" };
        AutomationProperties.SetName(_switchNext, T("Nächster Monitor", "Next monitor"));
        ToolTip.SetTip(_switchNext, T("Nächster Monitor (Strg+Alt+Umschalt+→, zurück mit ←)", "Next monitor (Ctrl+Alt+Shift+→, back with ←)"));
        _switchNext.Click += (_, _) => NextMonitor(1);
        _switchBox.Children.Add(_switch);
        _switchBox.Children.Add(_switchNext);

        StateChanged += (_, _) => UpdateMonitors();
        AttachedToVisualTree += (_, e) =>
        {
            _screens = (e.Root as TopLevel)?.Screens;
            if (_screens is not null)
            {
                _screens.Changed += ScreensChanged;
            }

            UpdateMonitors();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_screens is not null)
            {
                _screens.Changed -= ScreensChanged;
                _screens = null;
            }
        };
    }

    private Control BuildMonitorPanel()
    {
        _sketchNote.TextWrapping = TextWrapping.Wrap;
        _sketch.SelectionChanged += (_, _) => UpdateMonitorButtons();
        _useMonitors.Click += (_, _) => UseMonitors(SessionDisplay.SettingOf(_sketch.Selected, _sketch.Monitors.Count));
        _allMonitors.Click += (_, _) => UseMonitors("all");
        _noMonitors.Click += (_, _) => UseMonitors("one");
        return new StackPanel
        {
            Spacing = 12,
            Width = MonitorSketch.SketchWidth,
            Children =
            {
                Ui.Text(T("Monitore für diese Sitzung", "Monitors for this session"), null, 15, FontWeight.SemiBold),
                _sketch,
                _sketchNote,
                new ActionBar { Children = { _useMonitors, _allMonitors, _noMonitors } },
            },
        };
    }

    // ================================================================= "Monitore": which of this computer's the session lies over

    private void ScreensChanged(object? sender, EventArgs e) => Ui.Post(UpdateMonitors);

    /// <summary>The panel shows this computer's monitors as they are now, the ones of this session chosen.</summary>
    private void ShowMonitorChoice()
    {
        var available = SessionDisplay.Ordered(SessionHub.AvailableMonitors());
        var chosen = SessionDisplay.MonitorsFor(_connection, available);
        _sketch.Show(available, [.. chosen.Select(monitor => available.ToList().IndexOf(monitor) + 1)]);
        UpdateMonitorButtons();
    }

    private void UpdateMonitorButtons()
    {
        var chosen = _sketch.Selected.Select(number => _sketch.Monitors[number - 1]).ToList();
        var together = SessionDisplay.AreTogether(chosen);
        _sketchNote.IsVisible = !together;
        var now = SessionDisplay.MonitorsFor(_connection, _sketch.Monitors);
        _useMonitors.IsEnabled = chosen.Count > 0 && together && !chosen.SequenceEqual(now);
        _allMonitors.IsEnabled = now.Count != _sketch.Monitors.Count;
        _noMonitors.IsEnabled = now.Count > 0;
    }

    private void UseMonitors(string setting)
    {
        _monitors.Flyout?.Hide();
        SessionHub.UseMonitors(this, setting);
        FocusScreen();
    }

    /// <summary>The choice stays with the connection.</summary>
    internal void KeepMonitors(string setting) => Keep(connection => connection with { Monitors = setting });

    /// <summary>
    /// The desktop gets these monitors (two or more) or one of the window's size (none, or one). <paramref name="reconnect"/>: a server that
    /// does not follow while the session runs gets a new connection, which asks for them from the start.
    /// </summary>
    internal async Task FollowMonitorsAsync(IReadOnlyList<ScreenMonitor> monitors, bool reconnect)
    {
        if (!_isConnected || _backend is not { } backend || _run is not { } run)
        {
            return; // the next connection takes them
        }

        var followed = false;
        try
        {
            followed = backend is IScreenMonitors desktop && await desktop.SetMonitorsAsync(monitors, run.Token);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            return; // the session ended meanwhile
        }

        if (!ReferenceEquals(_backend, backend) || run.IsCancellationRequested)
        {
            return;
        }

        if (followed)
        {
            if (monitors.Count < 2)
            {
                // One monitor again: the fixed size of the connection, else the window's.
                var (width, height) = ((IScreenHost)this).WantedSize();
                backend.Resize(width > 0 ? width : _wantedWidth, height > 0 ? height : _wantedHeight);
            }

            RequestDraw();
        }
        else if (reconnect)
        {
            Log.Info($"Session {_connection.Id}: the server does not change its monitors while the session runs - connecting again.");
            Start();
        }
    }

    // ================================================================= the switcher: which of the desktop's monitors is shown here

    /// <summary>
    /// The part of a picture of this size to show: the chosen monitor in a tab or window, else everything (full screen always shows it all).
    /// The engine's layout counts only when it is the one of this picture (a server may have made something else of it).
    /// </summary>
    private PixelRect RegionOf(int width, int height)
    {
        var layout = _backend is IScreenMonitors desktop ? desktop.Monitors : [];
        if (layout.Count > 0 && (layout.Max(monitor => monitor.Left + monitor.Width) != width || layout.Max(monitor => monitor.Top + monitor.Height) != height))
        {
            layout = [];
        }

        if (!ReferenceEquals(layout, _layout) && !(layout.Count == 0 && _layout.Count == 0))
        {
            // The desktop has other monitors: the switcher follows, and shows all of them until one is chosen.
            _layout = layout;
            _shownMonitor = AllMonitors;
            UpdateMonitors();
        }

        return !_isFullScreen && _shownMonitor >= 0 && _shownMonitor < _layout.Count
            ? new PixelRect(_layout[_shownMonitor].Left, _layout[_shownMonitor].Top, _layout[_shownMonitor].Width, _layout[_shownMonitor].Height)
            : new PixelRect(0, 0, width, height);
    }

    /// <summary>Shows this monitor of the desktop here (<see cref="AllMonitors"/>: the whole desktop).</summary>
    internal void ShowMonitor(int index)
    {
        if (index >= _layout.Count || index == _shownMonitor)
        {
            return;
        }

        _shownMonitor = Math.Max(AllMonitors, index);
        UpdateMonitors();
        RequestDraw();
        FocusScreen();
    }

    /// <summary>The next (1) or previous (-1) one: the monitors in their order, then all of them.</summary>
    internal void NextMonitor(int step)
    {
        if (_layout.Count > 1)
        {
            var places = _layout.Count + 1;
            ShowMonitor((_shownMonitor + 1 + step + places) % places - 1);
        }
    }

    /// <summary>Strg+Alt+Umschalt+→ / ← while the switcher shows; true: taken.</summary>
    private bool SwitchKey(KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Right or Avalonia.Input.Key.Left) || e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift) || !_switchBox.IsVisible)
        {
            return false;
        }

        NextMonitor(e.Key == Avalonia.Input.Key.Right ? 1 : -1);
        return true;
    }

    /// <summary>"Monitore" from two monitors of this computer on; the switcher while a desktop over several is shown in a tab or window.</summary>
    private void UpdateMonitors()
    {
        var takes = TakesMonitors && SessionHub.AvailableMonitors().Count > 1;
        _monitors.IsVisible = _fullMonitors.IsVisible = takes;
        // While it connects, the monitors it asked for are settled.
        _monitors.IsEnabled = _fullMonitors.IsEnabled = _isConnected || _reconnect.IsVisible;

        _switchBox.IsVisible = _isConnected && !_isFullScreen && _layout.Count > 1;
        var shown = _shownMonitor >= 0 && _shownMonitor < _layout.Count ? _layout[_shownMonitor] : null;
        _switch.Content = new IconLabel { Icon = "eye", Text = shown is null ? T("Alle", "All") : $"{_shownMonitor + 1}/{_layout.Count}" };
        var name = shown is null ? T("Zeigt alle Monitore der Sitzung", "Shows all monitors of the session") : F("Zeigt Monitor {0}", "Shows monitor {0}", _shownMonitor + 1);
        AutomationProperties.SetName(_switch, name);
        ToolTip.SetTip(_switch, name);
        if (_switch.Flyout is MenuFlyout { IsOpen: false } menu)
        {
            menu.ItemsSource = SwitchMenu();
        }
    }

    private List<Control> SwitchMenu()
    {
        var items = new List<Control> { Entry(T("Alle Monitore", "All monitors"), AllMonitors) };
        for (var index = 0; index < _layout.Count; index++)
        {
            items.Add(Entry(MonitorSketch.Label(index + 1, _layout[index]), index));
        }

        items.Add(new Separator());
        var next = new MenuItem { Header = T("Nächster Monitor", "Next monitor"), InputGesture = new KeyGesture(Avalonia.Input.Key.Right, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift) };
        next.Click += (_, _) => NextMonitor(1);
        items.Add(next);
        return items;

        MenuItem Entry(string text, int index)
        {
            var item = new MenuItem { Header = text, ToggleType = MenuItemToggleType.Radio, IsChecked = index == _shownMonitor };
            item.Click += (_, _) => ShowMonitor(index);
            return item;
        }
    }
}
