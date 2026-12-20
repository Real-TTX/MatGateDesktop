using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Mat.Remote.Contracts.Desk;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;
using MatGate.Dialogs;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>The connection type "Desk" (Desk-ID @ Konto): the page of the desk servers, the connection form, and a whole session against a fake server.</summary>
public sealed partial class UiTests
{
    /// <summary>The server end of the screen socket of a desk session: the test drives it as the server and the other computer would.</summary>
    private sealed class FakeDeskScreen : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<WebSocket> _far = new();

        public static FakeDeskScreen Install()
        {
            var server = new FakeDeskScreen();
            server._listener.Start();
            MatgateRelay.ConnectForTests = server.ConnectAsync;
            return server;
        }

        public Task<WebSocket> Far => _far.Task.WaitAsync(TimeSpan.FromSeconds(10));

        private async Task<WebSocket> ConnectAsync(Uri uri, string token, CancellationToken cancellationToken)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port, cancellationToken);
            var far = await _listener.AcceptTcpClientAsync(cancellationToken);
            _far.TrySetResult(WebSocket.CreateFromStream(far.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero));
            return WebSocket.CreateFromStream(client.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        }

        public static Task Send(WebSocket socket, string op, JsonObject data, byte[]? payload = null) =>
            socket.SendAsync(MatgateScreen.Encode(op, data, payload), WebSocketMessageType.Binary, true, CancellationToken.None);

        public static async Task<(string Op, JsonObject Data)> Receive(WebSocket socket)
        {
            var buffer = new byte[64 * 1024];
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            var (op, data, _) = MatgateScreen.Decode(buffer.AsMemory(0, result.Count));
            return (op, data);
        }

        public void Dispose()
        {
            MatgateRelay.ConnectForTests = null;
            _listener.Stop();
        }
    }

    /// <summary>The result of a task of the fake server, pumping the UI meanwhile (the code under test answers on the UI thread; blocking it would deadlock).</summary>
    private static T PumpTask<T>(Task<T> task, Window? window = null)
    {
        WaitUntil(() => task.IsCompleted, window);
        return task.GetAwaiter().GetResult();
    }

    private static void PumpTask(Task task, Window? window = null) => PumpTask(task.ContinueWith(_ => 0, TaskScheduler.Default), window);

    private static void WaitUntil(Func<bool> condition, Window? window = null)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < until && !condition();)
        {
            Settle(window);
        }

        Assert.True(condition(), "what the test waited for did not happen in 10 seconds");
    }

    private static void SignInSampleDesk() => TokenStore.Save(SampleData.DeskAccountId.ToString("D"), "mgd_ui-test", SecretKind.Desk);

    [AvaloniaFact]
    public void The_servers_page_lists_a_MatGate_server_and_a_MatDesk_as_one_entry_each_and_the_form_says_who_is_signed_in()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        var window = Open();

        // MatGate Büro (gateway and desk part, one entry) and Support Büro (MatDesk).
        window.KeyPressQwerty(PhysicalKey.Digit4, CommandModifier);
        Settle(window);
        var page = Assert.IsType<ServersPage>(window.CurrentPage);
        Assert.Equal(2, page.List.ItemCount);
        Assert.Equal(["Zugangsdaten", "Server"], window.Menu.Items.Select(item => item.Label));

        window.ShowServerForm(SampleData.DeskAccountId);
        Settle(window);
        Assert.Equal("Support Büro", window.ServerForm.NameBox.Text);
        Assert.Equal("https://desk.example.com", window.ServerForm.UrlBox.Text);
        Assert.StartsWith("MatDesk 0.10.0: Fernwartung", window.ServerForm.KindText.Text, StringComparison.Ordinal);
        Assert.True(window.ServerForm.Layout.Delete.IsVisible);
        Assert.False(window.ServerForm.Layout.Tabs.Items.OfType<TabItem>().ElementAt(1).IsVisible); // no library

        // "Zurück" is the page it came from.
        window.GoBack();
        Assert.IsType<ServersPage>(window.CurrentPage);

        window.ShowServerForm(SampleData.MatgateAccountId);
        Settle(window);
        Assert.Contains("Verbindungen und Fernwartung", window.ServerForm.KindText.Text, StringComparison.Ordinal);
        Assert.StartsWith("Angemeldet als Anna Schmidt", window.ServerForm.SignInText.Text, StringComparison.Ordinal);
        Assert.True(window.ServerForm.Layout.Tabs.Items.OfType<TabItem>().ElementAt(1).IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void A_server_is_added_through_its_form_found_out_by_itself_and_refused_when_nothing_answers()
    {
        using var data = new TestData();
        var answer = DeskApi.InfoPath;
        DeskServers.HandlerForTests = () => new DelegatingFake(request => request.RequestUri!.AbsolutePath == answer
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent(new DeskInfo(1, DeskApi.KindMatDesk, "MatDesk Büro", "0.1.0", true, DeskApi.Features)) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        MatgateService.HandlerForTests = () => new DelegatingFake(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var window = Open();
        window.ShowServers();
        window.ShowServerForm(null);
        Settle(window);
        var form = window.ServerForm;

        // Not an address: the error stands at its field.
        form.UrlBox.Text = "";
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => form.Layout.Fields.Find(nameof(ServerSource.ServerUrl))!.Error is not null, window);

        // A server that is neither.
        answer = "/somewhere-else";
        form.UrlBox.Text = "desk.test";
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => form.Layout.Fields.Find(nameof(ServerSource.ServerUrl))!.Error?.Contains("weder ein MatGate-Server noch ein MatDesk", StringComparison.Ordinal) == true, window);
        Assert.Empty(ServerSources.All());

        // A MatDesk: saved with the name the server gives, as a desk server only, and back on the page.
        answer = DeskApi.InfoPath;
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => ServerSources.All().Count == 1 && window.CurrentPage is ServersPage, window);
        var source = ServerSources.All().Single();
        Assert.Equal(("MatDesk Büro", "https://desk.test", ServerSourceKind.Desk), (source.Name, source.ServerUrl, source.Kind));
        Assert.Null(source.Matgate);
        Assert.Empty(MatgateService.Accounts());
        MatgateService.HandlerForTests = null;
        window.Close();
    }

    [AvaloniaFact]
    public void The_pages_of_a_desk_server_connect_to_a_desk_id_show_the_queue_the_computers_and_the_invitations()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        var window = Open(1280, 820);
        var opened = new List<RemoteConnection>();
        SessionLauncher.OpenForTests = opened.Add;
        try
        {
            // The tree: the MatDesk with its pages, the waiting queue with its number once read.
            PumpTask(ServerSources.RefreshQueuesAsync(), window);
            window.LibraryTree.ChooseDeskView(SampleData.DeskAccountId, DeskView.Queue);
            Settle(window);
            var queueRow = window.LibraryTree.Rows.Single(row => row.Id == LibraryTreeRow.DeskViewId(SampleData.DeskAccountId, DeskView.Queue));
            Assert.Equal((3, true), (queueRow.Count, queueRow.HasQueueCount));
            Assert.Contains(window.LibraryTree.Rows, row => row.Section == TreeSection.DeskServers);

            // Neue Verbindung: a wrong ID at its field, a right one opens (not saved), "In die Bibliothek" saves it.
            window.ShowDeskView(SampleData.DeskAccountId, DeskView.NewConnection);
            Settle(window);
            var page = window.DeskViewPage;
            Assert.Same(page, window.CurrentPage);
            page.DeskIdBox.Text = "12 34";
            page.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Empty(opened);
            page.DeskIdBox.Text = "482 915 307";
            page.ModeChoice.SelectedIndex = 1;
            page.ConnectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => opened.Count == 1, window);
            Assert.Equal(("482915307", SampleData.DeskAccountId, true), (opened[0].Host, opened[0].DeskAccountId, opened[0].DeskViewOnly));
            Assert.Null(LibraryService.FindConnection(opened[0].Id));
            page.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Single(LibraryService.Connections(), connection => connection.Host == "482915307" && connection.DeskAccountId == SampleData.DeskAccountId);

            // Warteschlange: who waits, "Ansehen" for a host that can be watched only.
            window.ShowDeskView(SampleData.DeskAccountId, DeskView.Queue);
            WaitUntil(() => page.Queue.ItemCount == 3, window);
            Save(window, "desk-queue-light");
            page.Queue.SelectedItem = page.Queue.List.Items.OfType<DeskSessionEntry>().First(entry => entry.Name == "MacBook Lena");
            Settle(window);
            Assert.True(page.QueueViewButton.IsEnabled);
            page.QueueViewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => opened.Count == 2, window);
            Assert.Equal(("615204873", true), (opened[1].Host, opened[1].DeskViewOnly));

            // Meine Computer: the devices and the saved computer, online ones first.
            window.ShowDeskView(SampleData.DeskAccountId, DeskView.Computers);
            WaitUntil(() => page.Computers.ItemCount == 3, window);
            Assert.Equal(["Kasse Hamburg", "Praxis Dr. Weber", "Server Keller"], page.Computers.List.Items.OfType<DeskComputer>().Select(computer => computer.Name));

            // Einladungen: the list of the server, a new one, taking one back.
            window.ShowDeskView(SampleData.DeskAccountId, DeskView.Invites);
            WaitUntil(() => page.Invites.ItemCount == 2, window);
            Assert.True(page.RevokeButton.IsVisible);
            page.NoteBox.Text = "Herr Kaya";
            page.InviteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => page.Message.IsVisible && page.Message.Text?.Contains("R9XC", StringComparison.Ordinal) == true, window);
        }
        finally
        {
            SessionLauncher.OpenForTests = null;
        }

        window.Close();
    }

    [AvaloniaFact]
    public void The_connection_form_asks_for_a_desk_id_and_an_account_instead_of_an_address()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        var window = Open();
        window.ShowConnectionForm(null);
        Settle(window);
        var form = window.ConnectionForm;

        form.ProtocolChoice.SelectedIndex = (int)ConnectionProtocol.Desk;
        Settle(window);
        Assert.False(form.AddressRow.IsVisible);
        Assert.False(form.DisplayTab.IsVisible);
        Assert.False(form.DomainField.IsVisible);
        Assert.True(form.DeskIdBox.IsEffectivelyVisible);
        Assert.True(form.DeskAccountChoice.IsEffectivelyVisible);
        Assert.Equal(-1, form.DeskAccountChoice.SelectedIndex); // two accounts: none is chosen
        form.DeskAccountChoice.SelectedIndex = 0;

        // Not nine digits: the error stands at the Desk-ID.
        form.NameBox.Text = "Kasse";
        form.DeskIdBox.Text = "12 34";
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.Equal("Die Desk-ID hat neun Ziffern (zum Beispiel 123 456 789).", form.Layout.Fields.Find("DeskId")!.Error);

        form.DeskIdBox.Text = "731 640 258";
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        var saved = LibraryService.Connections().Single(connection => connection.Name == "Kasse");
        Assert.Equal(("731640258", SampleData.DeskAccountId, ConnectionProtocol.Desk), (saved.Host, saved.DeskAccountId, saved.Protocol));

        // Opened again, the ID is shown in groups and the account is chosen.
        window.ShowConnectionForm(saved.Id);
        Settle(window);
        Assert.Equal("731 640 258", form.DeskIdBox.Text);
        Assert.Equal(0, form.DeskAccountChoice.SelectedIndex);
        window.Close();
    }

    [AvaloniaFact]
    public void A_desk_session_walks_through_password_waiting_and_picture_like_in_MatDesk()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        SignInSampleDesk();
        using var screenServer = FakeDeskScreen.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var connection = LibraryService.FindConnection(SampleData.KasseHamburgId)!;
        var view = SessionHub.Open(connection);
        Settle(window);
        Assert.Same(view, window.ShownSession);
        Assert.Equal("Desk · Support Büro", view.RouteText());
        Assert.False(view.BarParts.Display.IsVisible); // size and quality are the other computer's

        // The socket stands; MatGate greets the other computer.
        var far = PumpTask(screenServer.Far, window);
        var hello = PumpTask(FakeDeskScreen.Receive(far), window);
        Assert.Equal(DeskOps.Hello, hello.Op);
        var session = hello.Data["session"]!.GetValue<string>();
        WaitUntil(() => view.OverlayText.StartsWith("Der andere PC 731 640 258", StringComparison.Ordinal), window);

        // The other computer wants the password: the dialog asks, the answer goes back to it.
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = true }), window);
        WaitUntil(() => PasswordDialog.Current is not null, window);
        Assert.Equal("Kennwort", view.StateText);
        PasswordDialog.Current!.Answer("xk7p2q");
        var password = PumpTask(FakeDeskScreen.Receive(far), window);
        Assert.Equal((DeskOps.Password, "xk7p2q"), (password.Op, password.Data["password"]!.GetValue<string>()));

        // Waiting for the person at the other computer.
        WaitUntil(() => view.OverlayText.StartsWith("Warte auf Bestätigung am anderen PC", StringComparison.Ordinal), window);
        Assert.Equal("Warte auf Bestätigung", view.StateText);
        Assert.False(view.IsConnected);

        // Yes: the screen opens, a tile arrives and is drawn.
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
        PumpTask(FakeDeskScreen.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitUntil(() => view.IsConnected, window);
        Assert.Equal("Verbunden", view.StateText);
        Assert.Equal("", view.OverlayText);
        var pixels = new byte[200 * 100 * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            (pixels[index], pixels[index + 1], pixels[index + 2]) = ((byte)(index / 800), (byte)(60 + index / 400), 220);
        }

        var packed = ScreenTiles.Pack(pixels, 200 * 4, 0, 0, 200, 100);
        PumpTask(FakeDeskScreen.Send(far, ScreenTiles.Op, new() { ["seq"] = 1, ["key"] = true, ["format"] = ScreenTiles.Format, ["x"] = 100, ["y"] = 80, ["width"] = 200, ["height"] = 100, ["screenWidth"] = 640, ["screenHeight"] = 360 }, packed), window);
        Assert.Equal("screen.ack", PumpTask(FakeDeskScreen.Receive(far), window).Op);
        WaitUntil(() => view.HasPicture, window);
        Assert.Equal(new PixelSize(640, 360), view.PictureSize);

        // The status bar counts frames and data; the other computer ends the session: "Getrennt", with the reason.
        view.MeasureStatus();
        Assert.NotNull(view.LatestStatus);
        PumpTask(FakeDeskScreen.Send(far, "screen.ended", new() { ["message"] = "Der andere PC hat die Sitzung beendet." }), window);
        WaitUntil(() => view.StateText == "Getrennt", window);
        Assert.Contains("Der andere PC hat die Sitzung beendet.", view.OverlayText, StringComparison.Ordinal);

        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void Without_the_tray_closing_the_main_window_asks_once_before_it_ends_connected_sessions()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        SignInSampleDesk();
        using var screenServer = FakeDeskScreen.Install();
        // "Anwendung ins Tray minimieren" off (the default), "Vor dem Schließen fragen" on (the default)
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = true });
        Assert.False(SettingsService.Get().MinimizeToTray);
        // not HiddenOnExit: this test counts the ends App would do and keeps its window
        var window = new MainWindow { Width = 1280, Height = 820 };
        window.ShowFromTray();
        Settle(window);
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        try
        {
            // No session: the X ends MatGate at once, without a question.
            window.Close();
            Settle(window);
            Assert.Equal(1, exits);
            Assert.Null(ConfirmDialog.Current);

            // A connected session.
            var view = SessionHub.Open(LibraryService.FindConnection(SampleData.KasseHamburgId)!);
            Settle(window);
            var far = PumpTask(screenServer.Far, window);
            var session = PumpTask(FakeDeskScreen.Receive(far), window).Data["session"]!.GetValue<string>();
            PumpTask(FakeDeskScreen.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
            PumpTask(FakeDeskScreen.Send(far, DeskOps.Accepted, new() { ["session"] = session }), window);
            PumpTask(FakeDeskScreen.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
            WaitUntil(() => view.IsConnected, window);

            // The X asks once – the question of "Trennen"; a second close meanwhile asks no second time; "Abbrechen" leaves everything open.
            window.Close();
            WaitUntil(() => ConfirmDialog.Current is not null, window);
            var question = ConfirmDialog.Current!;
            Assert.Equal("Sitzung trennen?", question.Title);
            window.CloseToTrayOrExit();
            Settle(window);
            Assert.Same(question, ConfirmDialog.Current);
            question.Answer(false);
            Settle(window);
            Assert.Null(ConfirmDialog.Current);
            Assert.Equal(1, exits);
            Assert.True(window.IsVisible);
            Assert.True(view.IsConnected);
            Assert.Contains(view, SessionHub.OpenSessions);

            // Asked again, "Trennen": MatGate ends (App closes the sessions).
            window.Close();
            WaitUntil(() => ConfirmDialog.Current is not null, window);
            ConfirmDialog.Current!.Answer(true);
            WaitUntil(() => exits == 2, window);

            // "Vor dem Schließen fragen" off: the X ends MatGate at once.
            SettingsService.Update(settings => settings with { ConfirmCloseSession = false });
            window.Close();
            Settle(window);
            Assert.Equal(3, exits);
            Assert.Null(ConfirmDialog.Current);

            // With the tray the X only hides, without a question; the session stays.
            SettingsService.Update(settings => settings with { ConfirmCloseSession = true, MinimizeToTray = true });
            window.Close();
            Settle(window);
            Assert.False(window.IsVisible);
            Assert.Null(ConfirmDialog.Current);
            Assert.Equal(3, exits);
            Assert.True(view.IsConnected);
        }
        finally
        {
            ConfirmDialog.Current?.Answer(false);
            SessionHub.CloseAll();
            window.Hide();
        }
    }

    [AvaloniaFact]
    public void A_refusal_at_the_other_computer_says_so_and_a_cancelled_password_ends_quietly()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        SignInSampleDesk();
        using var screenServer = FakeDeskScreen.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var view = SessionHub.Open(LibraryService.FindConnection(SampleData.KasseHamburgId)!);
        var far = PumpTask(screenServer.Far, window);
        var hello = PumpTask(FakeDeskScreen.Receive(far), window);
        var session = hello.Data["session"]!.GetValue<string>();

        // The person says no.
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Denied, new() { ["session"] = session, ["reason"] = DeskDeniedReasons.Declined }), window);
        WaitUntil(() => view.StateText == "Abgelehnt", window);
        Assert.Contains("am anderen PC abgelehnt", view.OverlayText, StringComparison.Ordinal);
        Assert.False(view.IsConnected);
        SessionHub.CloseAll();

        // Nobody types the password: "Abgebrochen", no error.
        screenServer.Dispose();
        var screenAgain = FakeDeskScreen.Install();
        var second = SessionHub.Open(LibraryService.FindConnection(SampleData.KasseHamburgId)!);
        var farAgain = PumpTask(screenAgain.Far, window);
        var helloAgain = PumpTask(FakeDeskScreen.Receive(farAgain), window);
        PumpTask(FakeDeskScreen.Send(farAgain, DeskOps.Auth, new() { ["session"] = helloAgain.Data["session"]!.GetValue<string>(), ["passwordRequired"] = true }), window);
        WaitUntil(() => PasswordDialog.Current is not null, window);
        PasswordDialog.Current!.Answer(null);
        WaitUntil(() => second.StateText == "Getrennt", window);
        Assert.Equal("Abgebrochen.", second.OverlayText);
        SessionHub.CloseAll();

        // The session ends while the dialog is open (the server's deadline): the dialog closes by itself and the view says so.
        screenAgain.Dispose();
        var thirdServer = FakeDeskScreen.Install();
        var third = SessionHub.Open(LibraryService.FindConnection(SampleData.KasseHamburgId)!);
        var farThird = PumpTask(thirdServer.Far, window);
        var helloThird = PumpTask(FakeDeskScreen.Receive(farThird), window);
        PumpTask(FakeDeskScreen.Send(farThird, DeskOps.Auth, new() { ["session"] = helloThird.Data["session"]!.GetValue<string>(), ["passwordRequired"] = true }), window);
        WaitUntil(() => PasswordDialog.Current is not null, window);
        PumpTask(FakeDeskScreen.Send(farThird, DeskOps.Denied, new() { ["session"] = helloThird.Data["session"]!.GetValue<string>(), ["reason"] = "timeout" }), window);
        WaitUntil(() => PasswordDialog.Current is null, window);
        WaitUntil(() => third.StateText == "Keine Antwort", window);

        thirdServer.Dispose();
        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void A_watching_desk_session_shows_its_mode_asks_for_control_and_says_the_answers_in_words()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        SignInSampleDesk();
        using var screenServer = FakeDeskScreen.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var connection = LibraryService.SaveConnection(LibraryService.FindConnection(SampleData.KasseHamburgId)! with { DeskViewOnly = true });
        var view = SessionHub.Open(connection);
        Settle(window);

        // The hello asks for "Nur ansehen"; the person at the other computer says yes to watching.
        var far = PumpTask(screenServer.Far, window);
        var hello = PumpTask(FakeDeskScreen.Receive(far), window);
        Assert.Equal(DeskModes.View, hello.Data["mode"]!.GetValue<string>());
        var session = hello.Data["session"]!.GetValue<string>();
        Assert.False(view.ModePill.IsVisible);
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Auth, new() { ["session"] = session, ["passwordRequired"] = false }), window);
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Accepted, new() { ["session"] = session, ["mode"] = "view" }), window);
        PumpTask(FakeDeskScreen.Send(far, "screen.ready", new() { ["width"] = 640, ["height"] = 360 }), window);
        WaitUntil(() => view.IsConnected, window);
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = "view", ["reason"] = "start" }), window);
        var pixels = new byte[640 * 360 * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            (pixels[index], pixels[index + 1], pixels[index + 2]) = ((byte)(40 + index / 12000), (byte)(70 + index / 9000), 150);
        }

        PumpTask(FakeDeskScreen.Send(far, ScreenTiles.Op, new() { ["seq"] = 1, ["key"] = true, ["format"] = ScreenTiles.Format, ["x"] = 0, ["y"] = 0, ["width"] = 640, ["height"] = 360, ["screenWidth"] = 640, ["screenHeight"] = 360 }, ScreenTiles.Pack(pixels, 640 * 4, 0, 0, 640, 360)), window);
        Assert.Equal("screen.ack", PumpTask(FakeDeskScreen.Receive(far), window).Op);
        WaitUntil(() => view.HasPicture, window);

        // The badge, the direction and the button say it: watching.
        WaitUntil(() => view.ModePill.IsVisible, window);
        Assert.Equal(("Nur ansehen", DeskModes.View, "Sie sehen Kasse Hamburg"), (view.ModePill.Text, view.DeskMode, view.DirectionText));
        Assert.True(view.RequestControlButton.IsVisible);
        Assert.Contains("Sie sehen Kasse Hamburg", ToolTip.GetTip(window.SessionTabs.Last())?.ToString(), StringComparison.Ordinal);
        Save(window, "desk-view");

        // Nothing typed or clicked reaches the other computer while watching: the next thing it gets is the request.
        view.SendInput(new() { ["t"] = "k", ["s"] = 30, ["d"] = 1 });
        view.SendInput(new() { ["t"] = "m", ["x"] = 3, ["y"] = 4 });
        view.RequestControlButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(DeskOps.RequestControl, PumpTask(FakeDeskScreen.Receive(far), window).Op);
        Assert.False(view.RequestControlButton.IsEnabled);
        Assert.True(view.Notice.IsVisible);

        // No: said in words, and the button is there again.
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = "view", ["reason"] = "declined" }), window);
        WaitUntil(() => view.RequestControlButton.IsEnabled, window);
        Assert.Contains("abgelehnt", view.Notice.Text, StringComparison.Ordinal);
        Assert.Equal(DeskModes.View, view.DeskMode);

        // Yes: controlling - the badge is green, the button gone, input goes.
        view.RequestControlButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(DeskOps.RequestControl, PumpTask(FakeDeskScreen.Receive(far), window).Op);
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = "control", ["reason"] = "granted" }), window);
        WaitUntil(() => view.DeskMode == DeskModes.Control, window);
        Assert.Equal(("Steuern", "Sie steuern Kasse Hamburg"), (view.ModePill.Text, view.DirectionText));
        Assert.False(view.RequestControlButton.IsVisible);
        Assert.Contains("Steuerung erlaubt", view.Notice.Text, StringComparison.Ordinal);
        Assert.Contains("Sie steuern Kasse Hamburg", ToolTip.GetTip(window.SessionTabs.Last())?.ToString(), StringComparison.Ordinal);
        view.SendInput(new() { ["t"] = "k", ["s"] = 30, ["d"] = 1 });
        Assert.Equal("screen.input", PumpTask(FakeDeskScreen.Receive(far), window).Op);
        Save(window, "desk-control");

        // The person takes control back: watching again, the session stays.
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Mode, new() { ["session"] = session, ["mode"] = "view", ["reason"] = "revoked" }), window);
        WaitUntil(() => view.DeskMode == DeskModes.View, window);
        Assert.Contains("zurückgenommen", view.Notice.Text, StringComparison.Ordinal);
        Assert.True(view.IsConnected);
        Assert.True(view.RequestControlButton.IsVisible);

        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void A_host_that_cannot_be_only_watched_says_so_and_the_session_can_control_instead()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        SignInSampleDesk();
        using var screenServer = FakeDeskScreen.Install();
        SettingsService.Update(settings => settings with { OpenSessionIn = OpenSessionIn.Tab, ConfirmCloseSession = false });
        var window = Open(1280, 820);
        var view = SessionHub.Open(LibraryService.SaveConnection(LibraryService.FindConnection(SampleData.KasseHamburgId)! with { DeskViewOnly = true }));
        var far = PumpTask(screenServer.Far, window);
        var hello = PumpTask(FakeDeskScreen.Receive(far), window);
        PumpTask(FakeDeskScreen.Send(far, DeskOps.Denied, new() { ["session"] = hello.Data["session"]!.GetValue<string>(), ["reason"] = DeskDeniedReasons.ViewUnsupported }), window);
        WaitUntil(() => view.StateText == "Nur ansehen nicht möglich", window);
        Assert.Contains("stattdessen steuern", view.OverlayText, StringComparison.Ordinal);
        Assert.True(view.ControlInsteadButton.IsVisible);
        Save(window, "desk-view-unsupported");

        // "Stattdessen steuern": the next hello asks for control; the connection itself stays "Nur ansehen".
        screenServer.Dispose();
        using var again = FakeDeskScreen.Install();
        view.ControlInsteadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var farAgain = PumpTask(again.Far, window);
        var helloAgain = PumpTask(FakeDeskScreen.Receive(farAgain), window);
        Assert.Equal(DeskModes.Control, helloAgain.Data["mode"]!.GetValue<string>());
        Assert.False(view.ControlInsteadButton.IsVisible);
        Assert.True(LibraryService.FindConnection(SampleData.KasseHamburgId)!.DeskViewOnly);

        SessionHub.CloseAll();
        window.Close();
    }

    [AvaloniaFact]
    public void The_connection_form_chooses_between_steuern_and_nur_ansehen_for_a_desk_connection()
    {
        using var data = new TestData();
        SampleData.Create();
        SampleData.CreateDesk();
        var window = Open();
        window.ShowConnectionForm(SampleData.KasseHamburgId);
        Settle(window);
        var form = window.ConnectionForm;
        Assert.True(form.DeskModeChoice.IsEffectivelyVisible);
        Assert.Equal(0, form.DeskModeChoice.SelectedIndex);

        form.DeskModeChoice.SelectedIndex = 1;
        form.Layout.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
        Assert.True(LibraryService.FindConnection(SampleData.KasseHamburgId)!.DeskViewOnly);

        window.ShowConnectionForm(SampleData.KasseHamburgId);
        Settle(window);
        Assert.Equal(1, window.ConnectionForm.DeskModeChoice.SelectedIndex);

        // Other protocols have no such choice.
        window.ConnectionForm.ProtocolChoice.SelectedIndex = (int)ConnectionProtocol.Rdp;
        Settle(window);
        Assert.False(window.ConnectionForm.DeskModeChoice.IsEffectivelyVisible);
        window.Close();
    }

    private sealed class DelegatingFake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    private static HttpContent JsonContent<T>(T value) => System.Net.Http.Json.JsonContent.Create(value, options: DeskApi.Json);
}
