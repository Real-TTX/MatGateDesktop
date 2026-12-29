using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;

namespace MatGate.Sessions;

/// <summary>
/// A session of an agent (<see cref="MatgateAgents"/>): its screen, its files or one of its terminals, in the same view as every other session. What else the agent offers
/// is one button away in the bar and opens beside this session. Its screen has a pointer of its own (a PNG) and, with several monitors, a choice of the one that is shown.
/// </summary>
public sealed partial class SessionView
{
    private readonly Button _agentScreen = Ui.Button("monitor", T("Bildschirm", "Screen"));
    private readonly Button _agentFiles = Ui.Button("folder", T("Dateien", "Files"));
    private readonly Button _agentTerminal = Ui.Button("terminal", T("Terminal", "Terminal"));
    private readonly Button _agentMonitors = new() { IsVisible = false };
    private readonly MenuItem _agentMonitorsItem = new() { IsVisible = false };

    private bool IsAgent => _connection.Protocol.IsAgent();

    /// <summary>Ctrl+Alt+Del has a meaning there.</summary>
    private bool TakesSecureAttention => _connection.Protocol is ConnectionProtocol.Rdp or ConnectionProtocol.Desk
        || _connection.Agent is { Service: { Kind: ConnectionKind.Screen, WatchOnly: false }, Status.Platform: "windows" };

    /// <summary>The buttons for the agent's other services and for its monitors (tests).</summary>
    internal (Button Screen, Button Files, Button Terminal, Button Monitors) AgentButtons => (_agentScreen, _agentFiles, _agentTerminal, _agentMonitors);

    private void BuildAgent()
    {
        ServiceButton(_agentScreen, ConnectionKind.Screen);
        ServiceButton(_agentFiles, ConnectionKind.Files);
        ServiceButton(_agentTerminal, ConnectionKind.Terminal);
        _agentMonitors.Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        AutomationProperties.SetName(_agentMonitors, T("Monitor wählen", "Choose monitor"));
        ToolTip.SetTip(_agentMonitors, T("Welcher Monitor des Computers hier zu sehen ist", "Which monitor of the computer is shown here"));
        _agentMonitorsItem.Header = T("Monitor", "Monitor");
        _agentMonitorsItem.Icon = new IconLabel { Icon = "monitor" };
    }

    // One of its kind opens at once, several (terminals) are a menu; the one this session shows is left out.
    private void ServiceButton(Button button, ConnectionKind kind)
    {
        var others = _connection.Agent?.Status.Services.Where(service => service.Kind == kind && service != _connection.Agent.Service).ToList() ?? [];
        button.IsVisible = others.Count > 0;
        if (others.Count == 1)
        {
            button.Click += (_, _) => OpenService(others[0]);
        }
        else if (others.Count > 1)
        {
            var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
            foreach (var service in others)
            {
                var item = new MenuItem { Header = new TextBlock { Text = MatgateAgents.TitleOf(service) } };
                item.Click += (_, _) => OpenService(service);
                menu.Items.Add(item);
            }

            button.Flyout = menu;
        }
    }

    private void OpenService(AgentService service)
    {
        if (_connection.Agent is { } agent)
        {
            SessionHub.Open(MatgateAgents.With(_connection, agent.Status, service));
        }
    }

    /// <summary>The computer has other monitors, or shows another one: the choice in both bars follows. One monitor alone needs no choice.</summary>
    private void ShowAgentMonitors()
    {
        var monitors = (_backend as MatgateScreen)?.Monitors ?? AgentMonitors.None;
        _agentMonitors.IsVisible = _agentMonitorsItem.IsVisible = monitors.List.Count > 1;
        if (monitors.List.Count < 2)
        {
            return;
        }

        var place = monitors.List.ToList().FindIndex(monitor => monitor.Index == monitors.Shown);
        _agentMonitors.Content = new IconLabel { Icon = "monitor", Text = place < 0 ? T("Alle Monitore", "All monitors") : F("Monitor {0}", "Monitor {0}", place + 1) };
        Fill(((MenuFlyout)_agentMonitors.Flyout!).Items);
        Fill(_agentMonitorsItem.Items);

        void Fill(ItemCollection items)
        {
            items.Clear();
            for (var index = 0; index < monitors.List.Count; index++)
            {
                var monitor = monitors.List[index];
                items.Add(Choice(F("Monitor {0} · {1} × {2}", "Monitor {0} · {1} × {2}", index + 1, monitor.Width, monitor.Height), monitor.Index));
            }

            if (monitors.OffersAll)
            {
                items.Add(Choice(T("Alle Monitore", "All monitors"), Core.Models.AgentMonitors.All));
            }
        }

        MenuItem Choice(string text, int index)
        {
            var item = new MenuItem { Header = text, ToggleType = MenuItemToggleType.Radio, IsChecked = index == monitors.Shown };
            item.Click += (_, _) =>
            {
                (_backend as MatgateScreen)?.ShowMonitor(index);
                _surface.Focus();
            };
            return item;
        }
    }

    // The pointer of the agent's computer: a small PNG and the place in it that points.
    private void AgentCursor(JsonObject data, ReadOnlyMemory<byte> payload)
    {
        var png = payload.ToArray();
        var (x, y) = (data["x"] is JsonValue left && left.TryGetValue<int>(out var hotX) ? hotX : 0, data["y"] is JsonValue top && top.TryGetValue<int>(out var hotY) ? hotY : 0);
        Ui.Post(() =>
        {
            try
            {
                using var stream = new MemoryStream(png);
                var bitmap = new Bitmap(stream);
                _surface.Cursor = new Cursor(bitmap, new PixelPoint(Math.Clamp(x, 0, bitmap.PixelSize.Width - 1), Math.Clamp(y, 0, bitmap.PixelSize.Height - 1)));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                _surface.Cursor = Cursor.Default;
            }
        });
    }
}
