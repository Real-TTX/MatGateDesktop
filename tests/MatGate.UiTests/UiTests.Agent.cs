using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Matgate.Agent.Install;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>MatGate agents in the window: in the lists, as sessions with their other services beside them, and "Agent installieren".</summary>
public sealed partial class UiTests
{
    private const string OnlineAgent = """
        {"online":true,"machine":"WERK-01","platform":"windows","version":"0.28.0.5","services":[
          {"kind":"screen","id":"screen","title":"Screen","watchOnly":false},{"kind":"files","id":"files","title":"Files"},
          {"kind":"terminal","id":"claude","title":"Claude"},{"kind":"terminal","id":"powershell","title":"PowerShell"}]}
        """;

    [AvaloniaFact]
    public void An_agent_is_in_the_list_of_its_server_with_what_it_can_do()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateAgent();
        var server = SampleServer.SignIn();
        var opened = new List<RemoteConnection>();
        SessionLauncher.OpenForTests = opened.Add;
        var window = Open(1500);
        try
        {
            window.ShowServerConnections(SampleData.MatgateAccountId, "Rechenzentrum");
            Settle(window);
            var page = window.ServerConnectionsPage;
            Assert.Equal(["Git", "Leitstand", "SQL-Server", "Werkstatt-PC"], page.List.Items.OfType<MatgateConnectionItem>().Select(item => item.Name));

            // "Dateien" and "Terminal" only for an agent; it is never copied or taken over.
            page.List.SelectedIndex = 0;
            Settle(window);
            Assert.False(Action(page, "Dateien").IsVisible || Action(page, "Terminal").IsVisible);
            page.List.SelectedIndex = 3;
            Settle(window);
            Assert.True(Action(page, "Verbinden").IsEnabled && Action(page, "Dateien").IsVisible && Action(page, "Terminal").IsVisible && Action(page, "Bearbeiten").IsEnabled);
            Assert.False(Action(page, "Duplizieren").IsVisible || Action(page, "Übernehmen").IsVisible);
            Save(window, "agent-list");
            Click(Action(page, "Dateien"));
            Assert.Equal(SampleData.MatgateAgentId, Assert.Single(opened).MatgateConnectionId);

            // Its form: name, folder, notes - no protocol to choose, no address, no login.
            window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateAgentId);
            Settle(window);
            var form = window.MatgateConnectionForm;
            Save(window, "agent-form");
            Assert.Equal((false, false, false), (form.ProtocolField.IsVisible, form.SignInTab.IsVisible, form.AddressRow.IsVisible));
            form.NameBox.Text = "Werkstatt";
            Click(form.Layout.Save);
            WaitUntil(() => server.Writes.Count == 1, window);
            Assert.Equal("""{"name":"Werkstatt"}""", server.Writes[0].Body);

            // The same form for another connection has everything again.
            window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateSqlId);
            Settle(window);
            Assert.True(form.ProtocolField.IsVisible && form.SignInTab.IsVisible && form.AddressRow.IsVisible);
        }
        finally
        {
            SessionLauncher.OpenForTests = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void An_agent_that_is_not_there_is_told_where_it_was_opened()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateAgent();
        SampleServer.SignIn();
        var window = Open(1500);
        window.ShowServerConnections(SampleData.MatgateAccountId, "Rechenzentrum");
        Settle(window);
        var page = window.ServerConnectionsPage;
        page.List.SelectedIndex = 3;
        Click(Action(page, "Verbinden"));
        WaitUntil(() => page.Message.IsVisible, window);
        Assert.Equal("„Werkstatt-PC“ ist nicht verbunden. Ist der Computer an?", page.Message.Text);
        Assert.Empty(SessionHub.OpenSessions);
        window.Close();
    }

    [AvaloniaFact]
    public void The_screen_of_an_agent_offers_its_monitors_and_its_other_services()
    {
        using var data = new TestData();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        SampleData.Create();
        SampleData.CreateAgent();
        SampleServer.SignIn().AgentStatus = OnlineAgent;
        using var matgate = new AgentSockets();
        var window = Open(1500);
        try
        {
            window.ShowServerConnections(SampleData.MatgateAccountId, "Rechenzentrum");
            Settle(window);
            window.ServerConnectionsPage.List.SelectedIndex = 3;
            Click(Action(window.ServerConnectionsPage, "Verbinden"));
            WaitUntil(() => SessionHub.OpenSessions.Count == 1, window);
            var view = SessionHub.OpenSessions[0];
            Assert.Equal(("Werkstatt-PC", ConnectionKind.Screen), (view.Connection.Name, view.Connection.Kind));
            var (screen, files, terminal, monitors) = view.AgentButtons;
            Assert.False(screen.IsVisible || monitors.IsVisible); // this is the screen
            Assert.True(files.IsVisible && terminal.IsVisible);

            WaitUntil(() => matgate.Sockets.Count == 1, window);
            matgate.Send(0, "screen.ready", new JsonObject
            {
                ["width"] = 1920, ["height"] = 1080, ["watchOnly"] = false, ["monitor"] = 1, ["allMonitors"] = true,
                ["monitors"] = new JsonArray(
                    new JsonObject { ["index"] = 0, ["width"] = 1920, ["height"] = 1080, ["primary"] = true },
                    new JsonObject { ["index"] = 1, ["width"] = 1280, ["height"] = 1024, ["primary"] = false }),
            });
            WaitUntil(() => monitors.IsVisible, window);
            Assert.Equal("Monitor 2", ((IconLabel)monitors.Content!).Text);
            var choices = ((MenuFlyout)monitors.Flyout!).Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Monitor 1 · 1920 × 1080", "Monitor 2 · 1280 × 1024", "Alle Monitore"], choices.Select(item => item.Header));
            Assert.Equal([false, true, false], choices.Select(item => item.IsChecked));
            Save(window, "agent-screen");
            choices[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => matgate.Received(0).Any(frame => frame.Op == "screen.config" && frame.Data["monitor"]?.GetValue<int>() == -2), window);

            // A pointer that is no picture is no reason to fall over; the arrow stays.
            matgate.Send(0, "screen.cursor", new JsonObject { ["x"] = 0, ["y"] = 0 }, [1, 2, 3]);
            Settle(window);

            // Two terminals: a menu. Each opens beside this one, once.
            var programs = ((MenuFlyout)terminal.Flyout!).Items.OfType<MenuItem>().ToList();
            Assert.Equal(["Claude", "PowerShell"], programs.Select(item => ((TextBlock)item.Header!).Text));
            programs[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => SessionHub.OpenSessions.Count == 2 && matgate.Sockets.Count == 2, window);
            var shell = SessionHub.OpenSessions.Single(session => session != view);
            Assert.Equal(("Werkstatt-PC · PowerShell", ConnectionKind.Terminal), (shell.Connection.Name, shell.Connection.Kind));
            Assert.Contains("plugin=powershell", matgate.Asked[1].Query, StringComparison.Ordinal);
            matgate.Say(1, "PS C:\\Users\\Anna> ");
            matgate.Tell(1, """{"type":"ready"}""");
            WaitUntil(() => shell.IsConnected, window);
            Assert.True(shell.AgentButtons.Screen.IsVisible);
            Save(window, "agent-terminal");
            programs[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Settle(window);
            Assert.Equal(2, SessionHub.OpenSessions.Count);
        }
        finally
        {
            SessionHub.CloseAll();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void One_button_installs_the_agent_and_the_same_one_removes_it()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateAgent();
        var server = SampleServer.SignIn();
        var program = Path.Combine(data.Folder, "agent-installed");
        ElevatedAgent.InstalledProgramForTests = () => program;
        AgentPackage.HandlerForTests = () => new AgentRelease();
        var runs = new List<string>();
        ElevatedAgent.RunnerForTests = (_, arguments, _) =>
        {
            runs.Add(arguments[0]);
            if (arguments[0] == "setup")
            {
                File.WriteAllText(program, "");
            }
            else
            {
                File.Delete(program);
            }

            return Task.FromResult(0);
        };
        server.AgentStatus = OnlineAgent;
        var window = Open(1500);
        window.ShowServerConnections(SampleData.MatgateAccountId);
        Settle(window);
        var page = window.ServerConnectionsPage;
        Assert.Equal(AgentPackage.Platform is not null, page.AgentButton.IsVisible); // Linux: the agent's own setup
        if (AgentPackage.Platform is null)
        {
            window.Close();
            return;
        }

        // "Abbrechen": nothing happens.
        Click(page.AgentButton);
        WaitUntil(() => ConfirmDialog.Current is not null, window);
        Save(ConfirmDialog.Current!, "agent-install");
        ConfirmDialog.Current!.Answer(false);
        Settle(window);
        Assert.Empty(runs);

        Click(page.AgentButton);
        WaitUntil(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitUntil(() => page.AgentButton.IsEnabled && ((IconLabel)page.AgentButton.Content!).Text == "Agent entfernen", window);
        Assert.StartsWith($"„{AgentSetup.ComputerName}“ ist jetzt über „MatGate Büro“ erreichbar.", page.Message.Text, StringComparison.Ordinal);
        Assert.Contains(page.List.Items.OfType<MatgateConnectionItem>(), item => item.Name == AgentSetup.ComputerName && item.ProtocolKind == ConnectionProtocol.Agent);
        Save(window, "agent-installed");

        Click(page.AgentButton);
        WaitUntil(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitUntil(() => page.AgentButton.IsEnabled && ((IconLabel)page.AgentButton.Content!).Text == "Agent installieren", window);
        Assert.Equal(["setup", "uninstall"], runs);
        Assert.Equal([HttpMethod.Post, HttpMethod.Delete], server.Writes.Select(write => write.Method));

        // A server that knows no agents has no button.
        SettingsService.UpdateMatgateAccounts(accounts => [.. accounts.Select(account => account with { Features = [] })]);
        page.Refresh();
        Assert.False(page.AgentButton.IsVisible);
        window.Close();
    }

    private sealed class AgentRelease : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var program = "agent"u8.ToArray();
            HttpContent content = request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal)
                ? System.Net.Http.Json.JsonContent.Create(new { version = "0.28.0.5", sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(program)), size = program.Length })
                : new ByteArrayContent(program);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    /// <summary>The server end of every WebSocket the app opens.</summary>
    private sealed class AgentSockets : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly ConcurrentDictionary<int, ConcurrentQueue<(string Op, JsonObject Data)>> _received = new();

        public AgentSockets()
        {
            _listener.Start();
            MatgateRelay.ConnectForTests = async (uri, token, cancellationToken) =>
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port, cancellationToken);
                var far = WebSocket.CreateFromStream((await _listener.AcceptTcpClientAsync(cancellationToken)).GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
                Asked.Add(uri);
                Sockets.Add(far);
                var number = Sockets.Count - 1;
                _ = Task.Run(() => ReadAsync(number, far), CancellationToken.None);
                return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
            };
        }

        public List<Uri> Asked { get; } = [];

        public List<WebSocket> Sockets { get; } = [];

        public IReadOnlyCollection<(string Op, JsonObject Data)> Received(int socket) => _received.GetOrAdd(socket, _ => []);

        public void Send(int socket, string op, JsonObject data, byte[]? payload = null) => Out(socket, MatgateScreen.Encode(op, data, payload), WebSocketMessageType.Binary);

        public void Say(int socket, string output) => Out(socket, System.Text.Encoding.UTF8.GetBytes(output), WebSocketMessageType.Binary);

        public void Tell(int socket, string json) => Out(socket, System.Text.Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text);

        public void Dispose()
        {
            MatgateRelay.ConnectForTests = null;
            _listener.Stop();
        }

        private void Out(int socket, ArraySegment<byte> bytes, WebSocketMessageType type) =>
            Task.Run(() => Sockets[socket].SendAsync(bytes, type, true, CancellationToken.None)).Wait(TimeSpan.FromSeconds(5));

        private async Task ReadAsync(int number, WebSocket socket)
        {
            var buffer = new byte[256 * 1024];
            try
            {
                while (true)
                {
                    var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    if (Asked[number].AbsolutePath.EndsWith("/screen", StringComparison.Ordinal))
                    {
                        var (op, data, _) = MatgateScreen.Decode(buffer.AsMemory(0, result.Count).ToArray());
                        _received.GetOrAdd(number, _ => []).Enqueue((op, data));
                    }
                }
            }
            catch (Exception exception) when (exception is WebSocketException or IOException or ObjectDisposedException)
            {
            }
        }
    }
}
