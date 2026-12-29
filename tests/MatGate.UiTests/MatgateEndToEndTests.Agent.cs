using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Matgate.Agent.Install;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>
/// The MatGate agent against a real Matgate and a real agent, the way a person does it: the button "Agent installieren", then the screen, the files and a terminal of this computer, and
/// "Agent entfernen". Opt-in besides MATGATE_E2E_MATGATE…: MATGATE_E2E_AGENT = the program matgate-agent - the test starts it as an ordinary program in its test mode (a drawn picture, no
/// input) in place of the setup with administrator rights - or "install": the agent of the release, really installed as a service (on a Mac with sudo in place of the password window).
/// That only on a throwaway computer: .github/workflows/agent.yml does both.
/// </summary>
public sealed partial class MatgateEndToEndTests
{
    private static readonly string? Agent = Environment.GetEnvironmentVariable("MATGATE_E2E_AGENT");

    [AvaloniaFact]
    public void One_button_installs_an_agent_whose_screen_files_and_terminal_open()
    {
        if (Server is null || Agent is null)
        {
            return; // opt-in
        }

        using var data = new TestData();
        var home = Agent == "install" ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Directory.CreateDirectory(Path.Combine(data.Folder, "home")).FullName;
        var file = Path.Combine(home, "matgate-e2e.txt");
        File.WriteAllText(file, "Hallo Äpfel");
        H264Codec.FetchForTests = null; // the real one, from Cisco
        using var agent = new StartedAgent(data.Folder, home);
        if (Agent == "install")
        {
            AgentPackage.HandlerForTests = null;
            ElevatedAgent.InstalledProgramForTests = null;
            ElevatedAgent.RunnerForTests = OperatingSystem.IsMacOS() ? AsRootAsync : null;
            Assert.False(ElevatedAgent.IsInstalled, "An agent is installed on this computer: this test is for a throwaway one.");
        }
        else
        {
            agent.PlaySetup();
        }

        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var account = MatgateService.Save(new MatgateAccount { Name = "Matgate Test", ServerUrl = Server });
        Wait(MatgateService.SignInAsync(account.Id, url => _ = Task.Run(() => AllowInBrowserAsync(url))), TimeSpan.FromSeconds(60));
        Wait(MatgateService.RefreshLibraryAsync(account.Id), TimeSpan.FromSeconds(30));
        Assert.True(MatgateService.Find(account.Id)!.HasAgents);

        var window = new MainWindow { Width = 1500, Height = 900 }.HiddenOnExit();
        window.ShowFromTray();
        window.ShowServerConnections(account.Id);
        var page = window.ServerConnectionsPage;
        try
        {
            Press(page.AgentButton);
            Until(() => ConfirmDialog.Current is not null, 10, "the question");
            ConfirmDialog.Current!.Answer(true);
            Pump();
            Until(() => page.AgentButton.IsEnabled, 150);
            Assert.True(page.Message.Text?.Contains("ist jetzt über", StringComparison.Ordinal) == true, page.Message.Text + agent.Said);
            Assert.Equal("Agent entfernen", ((IconLabel)page.AgentButton.Content!).Text);
            var item = page.List.Items.OfType<MatgateConnectionItem>().Single(one => one.Name == AgentSetup.ComputerName);
            Assert.Equal((ConnectionProtocol.Agent, true), (item.ProtocolKind, item.IsPrivate));
            page.List.SelectedItem = item;
            Shot(window, "agent-installed");

            // The screen. An agent that is really installed shows what the computer of the CI shows, or says why it cannot.
            Press(Named(page, "Verbinden"));
            Until(() => SessionHub.OpenSessions.Count == 1, 30, "the session: " + page.Message.Text);
            var screen = SessionHub.OpenSessions[0];
            Assert.Equal(ConnectionKind.Screen, screen.Connection.Kind);
            Until(() => (screen.IsConnected && screen.PicturesForE2E > (Agent == "install" ? 0 : 3)) || (Agent == "install" && screen.ReconnectButton.IsVisible), 60, "the picture: " + screen.StateText + " " + screen.MessageText + agent.Said);
            Shot(window, "agent-screen");
            if (Agent == "install")
            {
                // GitHub shows it as a note: a picture, or in words why there is none (a Mac nobody gave the permission on).
                Console.WriteLine($"::notice title=Screen of the installed agent::{screen.StateText} {screen.PictureSize} {screen.MessageText}");
            }
            else
            {
                var backend = Assert.IsType<MatgateScreen>(screen.BackendForE2E);
                Assert.Equal(H264Codec.IsSupported, backend.IsVideo);
                UseScreen(window, screen, backend);
            }

            // The files: what stands in the folder, up and down again.
            Press(screen.AgentButtons.Files);
            Until(() => SessionHub.OpenSessions.Count == 2, 30, "the files");
            var files = Assert.IsType<FilesView>(SessionHub.OpenSessions.Single(view => view.Connection.Kind == ConnectionKind.Files).Panel);
            Until(() => files.Entries.Count > 0, 30, "the folders");
            Assert.Contains(files.Entries, entry => entry.IsDirectory && entry.Name == "Home");
            Shot(window, "agent-files");
            var session = files.Session!;
            var folder = files.Entries.Single(entry => entry.Name == "Home").Path;
            var local = Path.Combine(data.Folder, "hoch.txt");
            File.WriteAllText(local, "von MatGate");
            Wait(session.UploadAsync(folder, local, null, CancellationToken.None), TimeSpan.FromSeconds(30));
            Assert.Equal("von MatGate", File.ReadAllText(Path.Combine(home, "hoch.txt")));
            var listing = session.ListAsync(folder, CancellationToken.None);
            Wait(listing, TimeSpan.FromSeconds(30));
            var back = Path.Combine(data.Folder, "zurueck.txt");
            Wait(session.DownloadAsync(listing.Result.Entries.Single(entry => entry.Name == "matgate-e2e.txt").Path, back, null, CancellationToken.None), TimeSpan.FromSeconds(30));
            Assert.Equal("Hallo Äpfel", File.ReadAllText(back));
            Wait(session.DeleteAsync([listing.Result.Entries.Single(entry => entry.Name == "hoch.txt").Path], CancellationToken.None), TimeSpan.FromSeconds(30));
            Assert.False(File.Exists(Path.Combine(home, "hoch.txt")));

            // The terminal: PowerShell here, a shell on a Mac; an answer the typed line does not contain.
            OpenShell();
            Until(() => SessionHub.OpenSessions.Count == 3, 30, "the terminal");
            var terminal = SessionHub.OpenSessions.Single(view => view.Connection.Kind == ConnectionKind.Terminal);
            Until(() => terminal.IsConnected && terminal.Terminal!.Buffer.ScreenText().Trim().Length > 0, 40, "the prompt: " + terminal.StateText);
            Until(() => false, 2);
            terminal.Terminal!.Paste(OperatingSystem.IsWindows() ? "echo ('Mat' + 'Gate-' + (6*7))\r" : "echo MatGate-$((6*7))\r");
            Until(() => terminal.Terminal.Buffer.ScreenText().Contains("MatGate-42", StringComparison.Ordinal), 20, "the answer: " + terminal.Terminal.Buffer.ScreenText());
            Shot(window, "agent-terminal");

            // Closed and opened again it is the same program: the agent keeps it running and says what stood there.
            _ = SessionHub.CloseAsync(terminal);
            Until(() => SessionHub.OpenSessions.Count == 2, 10, "closing");
            Until(() => false, 1);
            OpenShell();
            Until(() => SessionHub.OpenSessions.Count == 3, 30, "the terminal again");
            var same = SessionHub.OpenSessions.Single(view => view.Connection.Kind == ConnectionKind.Terminal);
            Until(() => same.IsConnected && same.Terminal!.Buffer.ScreenText().Contains("MatGate-42", StringComparison.Ordinal), 30, "what stood there: " + same.Terminal!.Buffer.ScreenText());

            void OpenShell()
            {
                var button = screen.AgentButtons.Terminal;
                if (button.Flyout is not MenuFlyout menu)
                {
                    Press(button); // the only one
                    return;
                }

                var programs = menu.Items.OfType<MenuItem>().ToDictionary(one => ((TextBlock)one.Header!).Text!);
                var shell = programs.Keys.SingleOrDefault(name => name is "PowerShell" or "Shell" or "Terminal");
                Assert.True(shell is not null, "programs: " + string.Join(", ", programs.Keys));
                programs[shell].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
        }
        finally
        {
            SessionHub.CloseAll();
            if (page.AgentButton.IsEnabled && ((IconLabel)page.AgentButton.Content!).Text == "Agent entfernen")
            {
                Press(page.AgentButton);
                Until(() => ConfirmDialog.Current is not null, 10, "the question");
                ConfirmDialog.Current!.Answer(true);
                Until(() => page.AgentButton.IsEnabled, 120, "removing");
            }

            File.Delete(file);
        }

        Assert.Equal("Der Agent ist entfernt.", page.Message.Text);
        Assert.False(ElevatedAgent.IsInstalled);
        Assert.DoesNotContain(MatgateService.Library(account.Id)!.Connections, one => one.ProtocolKind == ConnectionProtocol.Agent);
        Wait(MatgateService.SignOutAsync(account.Id), TimeSpan.FromSeconds(15));
        window.Close();
    }

    /// <summary>Mouse and keys of the window reach the computer (its test mode says what it would have done), and its other monitor and all of them can be shown.</summary>
    private static void UseScreen(MainWindow window, SessionView screen, MatgateScreen backend)
    {
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        backend.AgentSaid += said.Enqueue;
        var middle = screen.TranslatePoint(new Point(screen.Bounds.Width / 2, screen.Bounds.Height / 2), window)!.Value;
        window.MouseMove(middle, RawInputModifiers.None);
        window.MouseDown(middle, MouseButton.Left);
        window.MouseUp(middle, MouseButton.Left);
        window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
        window.KeyRelease(Key.A, RawInputModifiers.None, PhysicalKey.A, "a");
        Until(() => said.Contains("key 1e up"), 10, "the input: " + string.Join(", ", said));
        foreach (var expected in new[] { "button 0 down", "button 0 up", "key 1e down" })
        {
            Assert.Contains(expected, said);
        }

        var monitors = screen.AgentButtons.Monitors;
        Assert.True(monitors.IsVisible);
        var one = screen.PictureSize;
        foreach (var name in new[] { "Alle Monitore", "Monitor 2", "Monitor 1" })
        {
            var choice = ((MenuFlyout)monitors.Flyout!).Items.OfType<MenuItem>().Single(item => ((string)item.Header!).StartsWith(name, StringComparison.Ordinal));
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Until(() => ((IconLabel)monitors.Content!).Text == name, 15, name);
            var pictures = screen.PicturesForE2E;
            Until(() => screen.PicturesForE2E > pictures + 3, 15, "a picture of " + name);
            Assert.Equal(name == "Alle Monitore", screen.PictureSize.Width > one.Width);
            Shot(window, "agent-screen-" + name.Replace(' ', '-').ToLowerInvariant());
        }
    }

    // A Mac without a person: sudo runs what the password window would have allowed, word for word.
    private static async Task<int> AsRootAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(program))); // as the app does it both times: a checked copy runs, also to remove the installed one
        using var process = Process.Start(new ProcessStartInfo("/usr/bin/sudo", ["-n", "/bin/sh", "-c", ElevatedAgent.MacShellCommand(program, arguments, sha256)])
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        Console.WriteLine(await output + await errors);
        return ElevatedAgent.ParseMacResult(await output, await errors, process.ExitCode).Exit;
    }

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button Named(ServerConnectionsPage page, string name) =>
        page.Actions.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == name || (button.Content as IconLabel)?.Text == name);

    private static void Until(Func<bool> done, double seconds, string? what = null)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end && !done();)
        {
            Pump();
        }

        Assert.True(what is null || done(), $"not in {seconds} seconds: {what}");
    }

    private static void Shot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("MATGATE_SCREENSHOTS") is { } shots)
        {
            Pump();
            Directory.CreateDirectory(shots);
            window.CaptureRenderedFrame()?.Save(Path.Combine(shots, $"e2e-{name}.png"));
        }
    }

    /// <summary>In place of the elevated setup: the real agent as an ordinary program, with the settings the setup would write.</summary>
    private sealed class StartedAgent(string folder, string home) : IDisposable
    {
        private readonly StringBuilder _said = new();
        private Process? _process;

        public string Said => Environment.NewLine + _said;

        public void PlaySetup()
        {
            var program = Path.Combine(folder, "agent-program");
            ElevatedAgent.InstalledProgramForTests = () => program;
            AgentPackage.HandlerForTests = () => new Package();
            ElevatedAgent.RunnerForTests = (_, arguments, _) =>
            {
                if (arguments[0] == "uninstall")
                {
                    End();
                    File.Delete(program);
                    return Task.FromResult(0);
                }

                Start([.. arguments]);
                File.WriteAllText(program, "");
                return Task.FromResult(ElevatedAgent.SetupOk);
            };
        }

        public void Dispose() => End();

        private void Start(List<string> arguments)
        {
            string After(string name) => arguments[arguments.IndexOf(name) + 1];
            var settings = Path.Combine(folder, "matgate-agent.json");
            using (var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                free.Start();
                File.WriteAllText(settings, JsonSerializer.Serialize(new
                {
                    token = File.ReadAllText(After("--token-file")).Trim(),
                    matgateUrl = After("--matgate-url"),
                    name = After("--name"),
                    port = ((IPEndPoint)free.LocalEndpoint).Port,
                    listenAddress = "127.0.0.1",
                    autoUpdate = false,
                    roots = new[] { new { name = "Home", path = home } },
                    terminals = new[]
                    {
                        new { id = "claude", title = "Claude Code", command = "cmd.exe /c claude", enabled = true },
                        OperatingSystem.IsWindows()
                            ? new { id = "powershell", title = "PowerShell", command = "powershell.exe -NoLogo -NoProfile", enabled = true }
                            : new { id = "shell", title = "Shell", command = "$SHELL -l", enabled = true },
                    },
                }));
            }

            var start = new ProcessStartInfo(Agent!, ["run", "--config", settings]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.Environment["MATGATE_AGENT_SCREEN_TEST"] = "1";
            _process = Process.Start(start)!;
            _process.OutputDataReceived += Hear;
            _process.ErrorDataReceived += Hear;
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        private void Hear(object sender, DataReceivedEventArgs line)
        {
            lock (_said)
            {
                _said.AppendLine(line.Data);
            }
        }

        private void End()
        {
            if (_process is { HasExited: false } running)
            {
                running.Kill(entireProcessTree: true);
                running.WaitForExit(5000);
            }

            _process = null;
        }

        private sealed class Package : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var program = "agent"u8.ToArray();
                HttpContent content = request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal)
                    ? System.Net.Http.Json.JsonContent.Create(new { version = "99.0.0", sha256 = Convert.ToHexString(SHA256.HashData(program)), size = program.Length })
                    : new ByteArrayContent(program);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }
        }
    }
}
