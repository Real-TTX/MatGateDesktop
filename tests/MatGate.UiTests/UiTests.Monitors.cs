using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Matgate.Display;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>The monitors of a running remote desktop: "Monitore" puts it over this computer's monitors and back, the switcher shows one of them in a tab.</summary>
public sealed partial class UiTests
{
    private static readonly ScreenMonitor LeftMonitor = new(-1920, 0, 1920, 1080, false);
    private static readonly ScreenMonitor MainMonitor = new(0, 0, 2560, 1440, true);
    private static readonly ScreenMonitor RightMonitor = new(2560, 0, 1920, 1080, false);

    [AvaloniaFact]
    public void Monitors_are_chosen_in_the_running_session_and_the_desktop_follows()
    {
        using var desk = new MonitorSession(LeftMonitor, MainMonitor, RightMonitor);
        var (window, view) = desk.Open();
        var screen = desk.Screen!;
        var (button, sketch, apply, all, inWindow) = view.MonitorPicker;
        Assert.True(button.IsEffectivelyVisible);
        Assert.False(view.MonitorSwitch.Box.IsVisible); // one monitor: nothing to switch
        Assert.Empty(screen.Monitors);

        // The panel: three tiles, none chosen; one and three have a gap between them, which no server takes.
        button.Flyout!.ShowAt(button);
        Settle(window);
        Assert.Equal(3, sketch.Tiles.Count);
        Assert.Empty(sketch.Selected);
        Assert.False(apply.IsEnabled);
        Assert.False(inWindow.IsEnabled);
        Assert.All([apply, all, inWindow], button => Assert.True(OperatingSystem.IsLinux() || ((MatGate.Controls.IconLabel)button.Content!).IsTextVisible));
        sketch.Tiles[0].IsChecked = true;
        sketch.Tiles[2].IsChecked = true;
        Assert.False(apply.IsEnabled);
        sketch.Tiles[0].IsChecked = false;
        sketch.Tiles[1].IsChecked = true;
        Assert.True(apply.IsEnabled);
        Settle(window);
        Save(window, "session-monitors");
        Click(apply);
        Settle(window);

        // The session lies over monitors two and three, the server has them, the connection keeps them - all in the same connection.
        var span = Assert.Single(SessionWindow.OpenSessions);
        Until(span, () => view.PictureSize == new PixelSize(4480, 1440));
        Assert.Equal([MainMonitor, RightMonitor], span.Spanned);
        Assert.Equal([MainMonitor, RightMonitor], Assert.Single(screen.Asked));
        Assert.Equal("2,3", LibraryService.FindConnection(view.Connection.Id)!.Monitors);
        Assert.True(view.IsFullScreen);
        Assert.False(view.MonitorSwitch.Box.IsVisible); // full screen shows them all
        Assert.Equal(1, desk.Connections);

        // "Im Fenster": back in its tab, one monitor of the window's size.
        Click(inWindow);
        Settle(window);
        Assert.Empty(SessionWindow.OpenSessions);
        Assert.Same(view, window.ShownSession);
        Assert.Empty(screen.Monitors);
        Assert.Equal("one", LibraryService.FindConnection(view.Connection.Id)!.Monitors);
        Assert.NotEqual(default, screen.Size);
        Assert.Equal(1, desk.Connections);

        // One monitor alone is the full screen on it: no layout for the server.
        SessionHub.UseMonitors(view, "3");
        Settle(window);
        span = Assert.Single(SessionWindow.OpenSessions);
        Assert.Equal(WindowState.FullScreen, span.WindowState);
        Assert.Empty(screen.Monitors);

        // From one over all of them, and to one again.
        SessionHub.UseMonitors(view, "all");
        Settle(span);
        Assert.Equal(3, span.Spanned.Count);
        Assert.Equal(3, screen.Monitors.Count);
        SessionHub.UseMonitors(view, "1");
        Settle(span);
        Assert.Empty(span.Spanned);
        Assert.Equal(WindowState.FullScreen, span.WindowState);
        Assert.Empty(screen.Monitors);
        Assert.Equal(1, desk.Connections);
    }

    [AvaloniaFact]
    public async Task An_automatic_update_waits_until_the_last_session_has_ended()
    {
        using var desk = new MonitorSession(MainMonitor);
        var installed = 0;
        var installer = UpdateCoordinator.Installer;
        UpdateCoordinator.Installer = _ =>
        {
            installed++;
            return Task.FromResult(installed > 1); // the first time a session was opened while it downloaded
        };
        try
        {
            desk.Open();
            await UpdateCoordinator.InstallOrWaitAsync(new UpdateManifest("9.9.9", "20261223", 1, "release", "", DateTimeOffset.UnixEpoch, null));
            await UpdateCoordinator.InstallWhenQuietAsync();
            Assert.Equal(0, installed);
            Assert.NotNull(UpdateCoordinator.Waiting);

            // quiet once may be a session that connects again; quiet twice is the end
            SessionHub.CloseAll();
            await UpdateCoordinator.InstallWhenQuietAsync();
            Assert.Equal(0, installed);
            await UpdateCoordinator.InstallWhenQuietAsync();
            Assert.Equal(1, installed);
            Assert.NotNull(UpdateCoordinator.Waiting);
            await UpdateCoordinator.InstallWhenQuietAsync();
            await UpdateCoordinator.InstallWhenQuietAsync();
            Assert.Equal(2, installed);
            Assert.Null(UpdateCoordinator.Waiting);
        }
        finally
        {
            UpdateCoordinator.Installer = installer;
        }
    }

    [AvaloniaFact]
    public void The_bar_of_a_session_back_in_its_tab_is_in_the_middle_again()
    {
        using var desk = new MonitorSession(MainMonitor, RightMonitor);
        var (window, view) = desk.Open();
        SessionHub.UseMonitors(view, "all");
        Until(window, () => SessionWindow.OpenSessions.Count == 1 && view.FullBarCentre is not null);
        Click(view.DockButton);
        Until(window, () => SessionWindow.OpenSessions.Count == 0);
        Assert.Null(view.FullBarCentre);
    }

    [AvaloniaFact]
    public void The_question_before_disconnecting_says_what_ends()
    {
        static RemoteConnection Of(ConnectionProtocol protocol) => new() { Name = "A", Protocol = protocol, Host = "a" };
        Assert.EndsWith("Die Programme dort laufen weiter.", SessionView.DisconnectText([Of(ConnectionProtocol.Rdp)]));
        Assert.EndsWith("Laufende Befehle werden beendet.", SessionView.DisconnectText([Of(ConnectionProtocol.Ssh), Of(ConnectionProtocol.Ssh)]));
        Assert.EndsWith("Laufende Übertragungen brechen ab.", SessionView.DisconnectText([Of(ConnectionProtocol.Smb)]));
        Assert.EndsWith("wird getrennt.", SessionView.DisconnectText([Of(ConnectionProtocol.Web)]));
        Assert.EndsWith("werden getrennt.", SessionView.DisconnectText([Of(ConnectionProtocol.Rdp), Of(ConnectionProtocol.Ssh)]));
    }

    [AvaloniaFact]
    public void A_new_connection_checks_the_certificate_except_a_remote_desktop()
    {
        using var data = new TestData();
        var window = UiTests.Open();
        window.ShowConnectionForm(null);
        Settle(window);
        var form = window.ConnectionForm;
        var protocol = form.GetLogicalDescendants().OfType<ComboBox>().First(box => box.ItemCount == Enum.GetValues<ConnectionProtocol>().Length - 1); // all but the agent, which is only on its server
        var switches = form.GetLogicalDescendants().OfType<ToggleSwitch>().Where(item => (Avalonia.Automation.AutomationProperties.GetName(item) ?? "").Contains("Zertifikat")).ToList();
        Assert.NotEmpty(switches);
        protocol.SelectedIndex = (int)ConnectionProtocol.Web;
        Assert.All(switches, item => Assert.False(item.IsChecked));
        protocol.SelectedIndex = (int)ConnectionProtocol.Rdp;
        Assert.All(switches, item => Assert.True(item.IsChecked));
        // set by hand: another protocol leaves it alone
        switches[0].IsChecked = false;
        switches[0].IsChecked = true;
        protocol.SelectedIndex = (int)ConnectionProtocol.WebDav;
        Assert.All(switches, item => Assert.True(item.IsChecked));
        window.Close();
    }

    [AvaloniaFact]
    public void A_server_that_does_not_follow_is_connected_again_with_the_monitors()
    {
        using var desk = new MonitorSession(MainMonitor, RightMonitor) { Follows = false };
        var (window, view) = desk.Open();
        var first = desk.Screen!;

        SessionHub.UseMonitors(view, "all");
        Until(window, () => desk.Connections == 2 && view.IsConnected);
        Assert.NotSame(first, desk.Screen);
        Assert.Equal(2, Assert.Single(SessionWindow.OpenSessions).Spanned.Count);
        Assert.Equal("all", view.Connection.Monitors);
    }

    [AvaloniaFact]
    public void The_switcher_shows_one_monitor_of_the_desktop_in_the_tab()
    {
        using var desk = new MonitorSession(MainMonitor, RightMonitor);
        var (window, view) = desk.Open();
        var screen = desk.Screen!;
        SessionHub.UseMonitors(view, "all");
        Settle(window);
        SessionHub.FullScreen(view); // "Vollbild beenden": the desktop keeps its monitors, the tab shows them all
        Settle(window);
        Assert.Same(view, window.ShownSession);
        Until(window, () => view.PictureSize == new PixelSize(4480, 1440));
        var (box, menu, next) = view.MonitorSwitch;
        Assert.True(box.IsEffectivelyVisible);
        Assert.Equal(SessionView.AllMonitors, view.ShownMonitor);
        Save(window, "session-monitors-all");

        // The menu names them; the second one: its part of the picture, and the mouse lands on it in the whole desktop's pixels.
        var entries = ((MenuFlyout)menu.Flyout!).Items.OfType<MenuItem>().Select(item => (string)item.Header!).ToList();
        Assert.Equal(["Alle Monitore", "1: 2560 × 1440 · Hauptmonitor", "2: 1920 × 1080", "Nächster Monitor"], entries);
        view.ShowMonitor(1);
        Until(window, () => view.PictureSize == new PixelSize(1920, 1080));
        Assert.Equal(new PixelRect(2560, 0, 1920, 1080), view.ShownRegion);
        Save(window, "session-monitors-second");
        screen.Inputs.Clear();
        var surface = view.GetLogicalDescendants().OfType<Image>().First(image => image.IsEffectivelyVisible && image.Bounds.Width > 200);
        var middle = surface.TranslatePoint(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2), window)!.Value;
        window.MouseMove(middle);
        Settle(window);
        var move = screen.Inputs.Last(input => input["t"]!.GetValue<string>() == "m");
        Assert.InRange(move["x"]!.GetValue<double>(), 2560 + 955, 2560 + 965);
        Assert.InRange(move["y"]!.GetValue<double>(), 535, 545);

        // On from there: all, one; back with the keys. The key does not go to the server, which was never asked for anything.
        Click(next);
        Assert.Equal(SessionView.AllMonitors, view.ShownMonitor);
        Click(next);
        Assert.Equal(0, view.ShownMonitor);
        const RawInputModifiers Keys = RawInputModifiers.Control | RawInputModifiers.Alt | RawInputModifiers.Shift;
        screen.Inputs.Clear();
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, Keys);
        Assert.Equal(SessionView.AllMonitors, view.ShownMonitor);
        Assert.DoesNotContain(screen.Inputs, input => input["t"]!.GetValue<string>() == "k" && input["d"]!.GetValue<double>() == 1);
        Assert.Single(screen.Asked);

        // Full screen shows every monitor whatever the tab showed.
        view.ShowMonitor(1);
        SessionHub.FullScreen(view);
        var span = Assert.Single(SessionWindow.OpenSessions);
        Until(span, () => view.PictureSize == new PixelSize(4480, 1440));
        view.RevealBarNow();
        Settle(span);
        Assert.Contains(view.FullBar.GetLogicalDescendants().OfType<Button>(), button => button.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(button) == "Monitore");
    }

    [AvaloniaFact]
    public void One_monitor_or_another_protocol_has_no_monitors_to_choose()
    {
        using (var single = new MonitorSession(MainMonitor))
        {
            var (_, view) = single.Open();
            Assert.False(view.MonitorPicker.Button.IsVisible);
        }

        using var vnc = new MonitorSession(MainMonitor, RightMonitor) { Protocol = ConnectionProtocol.Vnc };
        Assert.False(vnc.Open().View.MonitorPicker.Button.IsVisible);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>A session as a tab on a computer with these monitors, the engine a stand-in that draws its desktop.</summary>
    private sealed class MonitorSession : IDisposable
    {
        private readonly TestData _data = new();
        private MainWindow? _window;

        public MonitorSession(params ScreenMonitor[] monitors)
        {
            SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
            SessionHub.MonitorsForTests = monitors;
            SessionView.BackendForTests = (_, host) =>
            {
                Connections++;
                return Screen = new FakeDesktop(host, Follows);
            };
        }

        public bool Follows { get; init; } = true;

        public ConnectionProtocol Protocol { get; init; } = ConnectionProtocol.Rdp;

        public int Connections { get; private set; }

        public FakeDesktop? Screen { get; private set; }

        public (MainWindow Window, SessionView View) Open()
        {
            var credential = CredentialService.Save(new StoredCredential { Name = "Test", UserName = "demo" }, "demo-only-pw");
            var connection = LibraryService.SaveConnection(new RemoteConnection { Name = "Terminalserver", Protocol = Protocol, Host = "127.0.0.1", Port = 1, CredentialId = credential.Id });
            _window = UiTests.Open();
            var view = SessionHub.Open(connection);
            Until(_window, () => view.IsConnected && view.HasPicture);
            Settle(_window);
            return (_window, view);
        }

        public void Dispose()
        {
            SessionHub.CloseAll();
            _window?.Close();
            SessionView.BackendForTests = null;
            SessionHub.MonitorsForTests = null;
            _data.Dispose();
        }
    }

    /// <summary>A desktop as the engine has it: the size and the monitors asked for, each monitor in a colour of its own.</summary>
    private sealed class FakeDesktop(IScreenHost host, bool follows) : IScreenBackend, IScreenMonitors
    {
        public ConcurrentQueue<JsonObject> Inputs { get; } = new();

        public List<IReadOnlyList<ScreenMonitor>> Asked { get; } = [];

        public IReadOnlyList<ScreenMonitor> Monitors { get; private set; } = [];

        public (int Width, int Height) Size { get; private set; }

        public string Name => "Stand-in";

        public bool ClipImages => false;

        public bool ClipFiles => false;

        public bool Sound => false;

        public int ColorDepth => 32;

        public bool QualityColours => false;

        public Task<bool> SetMonitorsAsync(IReadOnlyList<ScreenMonitor> monitors, CancellationToken cancellationToken)
        {
            if (!follows)
            {
                return Task.FromResult(false);
            }

            if (monitors.Count > 1)
            {
                var (left, top) = (monitors.Min(monitor => monitor.Left), monitors.Min(monitor => monitor.Top));
                List<ScreenMonitor> wanted = [.. monitors.Select(monitor => monitor with { Left = monitor.Left - left, Top = monitor.Top - top })];
                if (!wanted.SequenceEqual(Monitors))
                {
                    Asked.Add(monitors);
                    Monitors = wanted;
                }
            }
            else
            {
                Monitors = [];
            }

            host.Dirty(0, 0, 1, 1);
            return Task.FromResult(true);
        }

        public bool WithFrame(FrameReader reader)
        {
            var (width, height) = Monitors.Count > 0
                ? (Monitors.Max(monitor => monitor.Left + monitor.Width), Monitors.Max(monitor => monitor.Top + monitor.Height))
                : Size.Width > 0 ? Size : (1280, 800);
            var pixels = new byte[width * height * 4];
            var colours = new uint[] { 0xFF2F6F9F, 0xFF3F8F5F, 0xFF9F5F2F };
            var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            foreach (var (monitor, index) in (Monitors.Count > 0 ? Monitors : [new ScreenMonitor(0, 0, width, height, true)]).Select((monitor, index) => (monitor, index)))
            {
                for (var row = monitor.Top; row < monitor.Top + monitor.Height; row++)
                {
                    words.Slice(row * width + monitor.Left, monitor.Width).Fill(colours[index % colours.Length]);
                }
            }

            reader(pixels, width * 4, width, height);
            return true;
        }

        public void Resize(int width, int height)
        {
            Size = (width, height);
            host.Dirty(0, 0, 1, 1);
        }

        public void Input(JsonObject data) => Inputs.Enqueue(data);

        public Task ConnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<string?> RunAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
            return null;
        }

        public void Clip(string op, JsonObject data, ReadOnlyMemory<byte> payload)
        {
        }

        public Task<ClipPiece> ClipReadAsync(string token, int index, long offset, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void SecureAttention()
        {
        }

        public void SoundEnabled(bool on)
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
