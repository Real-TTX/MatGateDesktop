using System.Net;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;
using MatGate.Dialogs;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>The connections of a MatGate server: the same page, menu, keys and form as the own ones, against a server in memory.</summary>
public sealed partial class UiTests
{
    /// <summary>The sample's server: gives its library and takes changes as Matgate 0.103 does.</summary>
    private sealed class SampleServer : HttpMessageHandler
    {
        public MatgateLibrary Library { get; set; } = MatgateService.Library(SampleData.MatgateAccountId)!;

        public List<(HttpMethod Method, string Path, string Body)> Writes { get; } = [];

        /// <summary>The next change is refused with this ("error", "field").</summary>
        public (string Error, string? Field)? Refuse { get; set; }

        /// <summary>The sample account gets a token: it can talk to this server.</summary>
        public static SampleServer SignIn()
        {
            var token = TokenStore.Save(SampleData.MatgateAccountId.ToString("D"), "mrd_test", SecretKind.Matgate);
            SettingsService.UpdateMatgateAccounts(accounts => [.. accounts.Select(account => account.Id == SampleData.MatgateAccountId ? account with { ProtectedToken = token } : account)]);
            var server = new SampleServer();
            MatgateService.HandlerForTests = () => server;
            return server;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/health")
            {
                return Json(new { status = "ok", app = "matgate", version = "0.103.0" });
            }

            if (path == "/app/api/library")
            {
                return Json(Library);
            }

            if (!path.StartsWith("/app/api/connections", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Writes.Add((request.Method, path, body));
            if (Refuse is { } refused)
            {
                Refuse = null;
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = System.Net.Http.Json.JsonContent.Create(new { error = refused.Error, field = refused.Field }) };
            }

            var id = request.Method == HttpMethod.Post ? Guid.NewGuid() : Guid.Parse(path.Split('/')[^1]);
            var others = Library.Connections.Where(item => item.Id != id).ToList();
            if (request.Method == HttpMethod.Delete)
            {
                Library = Library with { Revision = Guid.NewGuid().ToString("N"), Connections = others };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            var sent = JsonDocument.Parse(body).RootElement;
            var before = Library.Connections.FirstOrDefault(item => item.Id == id) ?? new MatgateConnectionItem { Id = id, Level = "Manage", CanDelete = true, IsPrivate = true };
            string Text(string name, string old) => sent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : old;
            var item = before with
            {
                Name = Text("name", before.Name), Protocol = Text("protocol", before.Protocol), Host = Text("host", before.Host), Folder = Text("folder", before.Folder), UserName = Text("userName", before.UserName),
                HasPassword = Text("password", before.HasPassword ? "x" : "").Length > 0, HasPrivateKey = Text("privateKey", before.HasPrivateKey ? "x" : "").Length > 0,
            };
            Library = Library with { Revision = Guid.NewGuid().ToString("N"), Connections = [.. others, item] };
            return Json(item, request.Method == HttpMethod.Post ? HttpStatusCode.Created : HttpStatusCode.OK);
        }

        private static HttpResponseMessage Json<T>(T value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = System.Net.Http.Json.JsonContent.Create(value, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
    }

    private static Button Action(ServerConnectionsPage page, string name) =>
        page.Actions.Children.OfType<Button>().Single(button => AutomationProperties.GetName(button) == name || (button.Content as IconLabel)?.Text == name);

    [AvaloniaFact]
    public void The_login_of_a_server_connection_is_set_kept_and_removed_from_the_form()
    {
        using var data = new TestData();
        SampleData.Create();
        var server = SampleServer.SignIn();
        var window = Open();
        window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateGitId);
        Settle(window);
        var form = window.MatgateConnectionForm;
        form.Layout.Tabs.SelectedIndex = 1;
        Settle(window);

        // Git has a key there, no password.
        Assert.True(form.PasswordField.IsVisible && form.KeyField.IsVisible);
        Assert.False(form.PasswordNoteRow.IsVisible || form.CredentialRow.IsVisible || form.RemovePasswordBox.IsVisible);
        Assert.StartsWith("Gespeichert", form.KeyBox.Watermark);
        Assert.Equal('●', form.PasswordBox.PasswordChar);

        // What the server refuses stands at the field; the password stays typed.
        form.PasswordBox.Text = "geheim-4711";
        server.Refuse = ("too_long", "password");
        Click(form.Layout.Save);
        WaitUntil(() => form.Layout.Fields.Find(nameof(MatgateConnectionDraft.Password))!.Error is not null, window);
        Assert.Same(form, window.CurrentPage);
        Assert.Equal("geheim-4711", form.PasswordBox.Text);
        Save(window, "server-form-signin-error-light");

        Click(form.Layout.Save);
        WaitUntil(() => window.CurrentPage != form, window);
        Assert.Equal("""{"password":"geheim-4711"}""", server.Writes[^1].Body);
        Assert.Equal("", form.PasswordBox.Text); // not kept in the form

        // Now there is one: "gespeichert"; the check box takes it away.
        window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateGitId);
        form.Layout.Tabs.SelectedIndex = 1;
        Settle(window);
        Assert.StartsWith("gespeichert", form.PasswordBox.Watermark);
        Assert.True(form.RemovePasswordBox.IsVisible);
        form.RemovePasswordBox.IsChecked = true;
        Assert.False(form.PasswordBox.IsEnabled);
        Click(form.Layout.Save);
        WaitUntil(() => window.CurrentPage != form, window);
        Assert.Equal("""{"password":""}""", server.Writes[^1].Body);

        // With credentials of the server: only their name.
        window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateErpId);
        form.Layout.Tabs.SelectedIndex = 1;
        Settle(window);
        Assert.True(form.CredentialRow.IsVisible);
        Assert.Contains(form.CredentialRow.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Support Müller");
        Assert.False(form.PasswordField.IsVisible || form.KeyField.IsVisible || form.PasswordNoteRow.IsVisible || form.UserBox.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void An_older_server_says_that_the_password_is_changed_there()
    {
        using var data = new TestData();
        SampleData.Create();
        SettingsService.UpdateMatgateAccounts(accounts => [.. accounts.Select(account => account with { LastVersion = "0.102.0" })]);
        var window = Open();
        window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateGitId);
        window.MatgateConnectionForm.Layout.Tabs.SelectedIndex = 1;
        Settle(window);
        Assert.True(window.MatgateConnectionForm.PasswordNoteRow.IsVisible);
        Assert.False(window.MatgateConnectionForm.PasswordField.IsVisible || window.MatgateConnectionForm.KeyField.IsVisible);
        Assert.True(window.MatgateConnectionForm.Layout.Save.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public void A_form_shows_what_changed_on_the_server_meanwhile_unless_something_was_typed()
    {
        using var data = new TestData();
        SampleData.Create();
        var server = SampleServer.SignIn();
        server.Library = server.Library with { Revision = "neu", Connections = [.. server.Library.Connections.Select(item => item.Id == SampleData.MatgateSqlId ? item with { Host = "sql02.rz.local" } : item)] };
        var window = Open();
        window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateSqlId);
        WaitUntil(() => window.MatgateConnectionForm.HostBox.Text == "sql02.rz.local", window);

        // Typed before the answer came: it stays, and only that is sent.
        server.Library = server.Library with { Revision = "neuer", Connections = [.. server.Library.Connections.Select(item => item.Id == SampleData.MatgateSqlId ? item with { Host = "sql03.rz.local" } : item)] };
        window.ShowMatgateConnectionForm(SampleData.MatgateAccountId, SampleData.MatgateSqlId);
        window.MatgateConnectionForm.NameBox.Text = "SQL neu";
        WaitUntil(() => MatgateService.FindConnection(SampleData.MatgateAccountId, SampleData.MatgateSqlId)!.Host == "sql03.rz.local", window);
        Settle(window);
        Assert.Equal("SQL neu", window.MatgateConnectionForm.NameBox.Text);
        Click(window.MatgateConnectionForm.Layout.Save);
        WaitUntil(() => window.CurrentPage != window.MatgateConnectionForm, window);
        Assert.Equal("""{"name":"SQL neu"}""", server.Writes.Single().Body);
        window.Close();
    }

    [AvaloniaFact]
    public void The_connections_of_a_server_have_the_same_page_menu_and_keys_as_the_own_ones()
    {
        using var data = new TestData();
        SampleData.Create();
        var server = SampleServer.SignIn();
        var window = Open();
        window.ShowServerConnections(SampleData.MatgateAccountId, "Rechenzentrum");
        Settle(window);
        var page = window.ServerConnectionsPage;
        Assert.Same(page, window.CurrentPage);
        Assert.Equal("MatGate Büro", page.Title);
        Assert.Equal(["Git", "Leitstand", "SQL-Server"], page.List.Items.OfType<MatgateConnectionItem>().Select(item => item.Name));
        Assert.Equal(LibraryTreeRow.MatgateFolderId(SampleData.MatgateAccountId, "Rechenzentrum"), window.Menu.Tree.Selected!.Id);

        // The right mouse button: the actions of the page for that row.
        var row = Assert.IsAssignableFrom<Control>(page.List.ContainerFromIndex(2));
        row.RaiseEvent(new ContextRequestedEventArgs());
        Settle(window);
        var menu = Assert.IsType<MenuFlyout>(page.Actions.LastMenu);
        Assert.Equal(["Verbinden", "Neue Verbindung", "Bearbeiten", "Duplizieren", "Übernehmen", "Aktualisieren", "Löschen"], menu.Items.OfType<MenuItem>().Select(item => AutomationProperties.GetName(item)));
        menu.Hide();

        // Watching only: no edit, no delete. Git may be changed, not deleted.
        page.List.SelectedIndex = 1;
        Assert.False(Action(page, "Bearbeiten").IsEnabled || Action(page, "Löschen").IsEnabled);
        page.List.SelectedIndex = 0;
        Assert.True(Action(page, "Bearbeiten").IsEnabled);
        Assert.False(Action(page, "Löschen").IsEnabled);

        // "Neue Verbindung": on this server, in this folder.
        Click(Action(page, "Neue Verbindung"));
        Settle(window);
        var form = window.MatgateConnectionForm;
        Assert.Same(form, window.CurrentPage);
        Assert.Equal("Rechenzentrum", form.FolderBox.Text);
        window.GoBack();
        Settle(window);
        Assert.Same(page, window.CurrentPage);

        // F2 edits, a double click connects, "Duplizieren" fills in a new one without the login.
        page.List.SelectedIndex = 2;
        Settle(window);
        ((ListBoxItem)page.List.ContainerFromIndex(2)!).Focus();
        window.KeyPressQwerty(PhysicalKey.F2, RawInputModifiers.None);
        Settle(window);
        Assert.Equal((form, "SQL-Server"), (window.CurrentPage, form.NameBox.Text));
        window.GoBack();
        Settle(window);
        page.List.SelectedIndex = 2;
        Click(Action(page, "Duplizieren"));
        Settle(window);
        Assert.Equal(("SQL-Server (Kopie)", "Rechenzentrum"), (form.NameBox.Text, form.FolderBox.Text));
        Assert.True(form.Layout.Message.IsVisible);
        Click(form.Layout.Save);
        WaitUntil(() => window.CurrentPage == page, window);
        Assert.Equal(HttpMethod.Post, server.Writes[^1].Method);
        WaitUntil(() => page.List.ItemCount == 4, window);
        Assert.True(page.Message.IsVisible); // "wurde gespeichert" on the page it came back to
        Save(window, "server-connections-light");

        // Del asks first, then the server deletes.
        page.List.SelectedItem = page.List.Items.OfType<MatgateConnectionItem>().Single(item => item.Name == "SQL-Server");
        Settle(window);
        ((ListBoxItem)page.List.ContainerFromIndex(page.List.SelectedIndex)!).Focus();
        var writes = server.Writes.Count;
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        WaitUntil(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(false);
        Settle(window);
        Assert.Equal(writes, server.Writes.Count);
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        WaitUntil(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitUntil(() => page.List.ItemCount == 3, window);
        Assert.Equal((HttpMethod.Delete, $"/app/api/connections/{SampleData.MatgateSqlId}"), (server.Writes[^1].Method, server.Writes[^1].Path));

        // Nothing there: the empty state has the button.
        server.Library = server.Library with { Revision = "leer", Connections = [], Folders = [] };
        Click(Action(page, "Aktualisieren"));
        WaitUntil(() => page.List.ItemCount == 0, window);
        Assert.Contains(page.GetVisualDescendants().OfType<EmptyState>().First().GetVisualDescendants().OfType<Button>(), button => (button.Content as IconLabel)?.Text == "Neue Verbindung");
        window.Close();
    }

    [AvaloniaFact]
    public void The_plus_of_the_menu_and_Del_work_for_what_is_chosen_on_a_server()
    {
        using var data = new TestData();
        SampleData.Create();
        var server = SampleServer.SignIn();
        var window = Open();
        var tree = window.Menu.Tree;
        window.ShowServerConnections(SampleData.MatgateAccountId, "Kunden/Müller GmbH");
        Settle(window);
        Click(tree.NewConnectionButton);
        Settle(window);
        Assert.Same(window.MatgateConnectionForm, window.CurrentPage);
        Assert.Equal("Kunden/Müller GmbH", window.MatgateConnectionForm.FolderBox.Text);

        tree.ChooseServer(SampleData.MatgateAccountId, "Rechenzentrum", SampleData.MatgateSqlId);
        Settle(window);
        Assert.Equal(SampleData.MatgateSqlId, tree.Selected!.Id);
        ((ListBoxItem)tree.List.ContainerFromIndex(tree.List.SelectedIndex)!).Focus();
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        WaitUntil(() => ConfirmDialog.Current is not null, window);
        ConfirmDialog.Current!.Answer(true);
        WaitUntil(() => window.CurrentPage == window.ServerConnectionsPage && window.ServerConnectionsPage.Message.IsVisible, window);
        Assert.Equal(HttpMethod.Delete, server.Writes.Single().Method);
        Assert.DoesNotContain(tree.Rows, row => row.Id == SampleData.MatgateSqlId);
        window.Close();
    }

    [AvaloniaFact]
    public void A_new_connection_can_be_kept_on_a_server_without_typing_it_again()
    {
        using var data = new TestData();
        SampleData.Create();
        var server = SampleServer.SignIn();
        var window = Open();
        window.ShowConnections();
        window.ShowConnectionForm(null);
        Settle(window);
        var own = window.ConnectionForm;
        Assert.True(own.Storage.Field.IsVisible);
        Assert.Equal(["Dieser Computer", "MatGate-Server „MatGate Büro“"], own.Storage.Choice.Items.OfType<string>());
        own.ProtocolChoice.SelectedIndex = (int)ConnectionProtocol.Ssh;
        own.NameBox.Text = "Backup";
        own.HostBox.Text = "backup.lab";
        own.NotesBox.Text = "nachts";
        own.QualityChoice.SelectedIndex = 1;
        Save(window, "connection-form-storage-light");

        own.Storage.Choice.SelectedIndex = 1;
        Settle(window);
        var form = window.MatgateConnectionForm;
        Assert.Same(form, window.CurrentPage);
        Assert.Equal(("Backup", "backup.lab", (int)ConnectionProtocol.Ssh), (form.NameBox.Text, form.HostBox.Text, form.ProtocolChoice.SelectedIndex));
        form.UserBox.Text = "root";
        form.PasswordBox.Text = "geheim";

        // Back to this computer and again to the server: nothing is lost, neither what only one of them has.
        form.Storage.Choice.SelectedIndex = 0;
        Settle(window);
        Assert.Same(own, window.CurrentPage);
        Assert.Equal(1, own.QualityChoice.SelectedIndex);
        own.HostBox.Text = "backup2.lab";
        own.Storage.Choice.SelectedIndex = 1;
        Settle(window);
        Assert.Equal(("backup2.lab", "root", "geheim"), (form.HostBox.Text, form.UserBox.Text, form.PasswordBox.Text));
        Click(form.Layout.Save);
        WaitUntil(() => window.CurrentPage == window.ConnectionsPage, window);
        var sent = JsonDocument.Parse(server.Writes.Single().Body).RootElement;
        Assert.Equal(("Backup", "ssh", "backup2.lab", "root", "geheim", "nachts"),
            (sent.GetProperty("name").GetString(), sent.GetProperty("protocol").GetString(), sent.GetProperty("host").GetString(), sent.GetProperty("userName").GetString(), sent.GetProperty("password").GetString(), sent.GetProperty("notes").GetString()));
        Assert.DoesNotContain(LibraryService.Connections(), connection => connection.Name == "Backup");
        Assert.Equal("", form.PasswordBox.Text);

        // An existing one stays where it is; MatGate Desk is not kept on a MatGate server.
        window.ShowConnectionForm(SampleData.MuellerErpId);
        Settle(window);
        Assert.False(own.Storage.Field.IsVisible);
        window.ShowConnectionForm(null);
        own.ProtocolChoice.SelectedIndex = (int)ConnectionProtocol.Desk;
        Settle(window);
        Assert.False(own.Storage.Field.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void On_a_locked_computer_the_connections_of_a_server_only_open()
    {
        using var data = new TestData();
        SampleData.Create();
        AccessPolicy.UsePolicyReaderForTests(name => name == "LockConfiguration");
        var window = Open();
        window.ShowServerConnections(SampleData.MatgateAccountId, "Rechenzentrum");
        window.Menu.Tree.ChooseServer(SampleData.MatgateAccountId, "Rechenzentrum", SampleData.MatgateSqlId);
        Settle(window);
        var page = window.ServerConnectionsPage;
        page.List.SelectedItem = page.List.Items.OfType<MatgateConnectionItem>().Single(item => item.Name == "SQL-Server");
        Assert.True(Action(page, "Verbinden").IsEnabled);
        Assert.False(Action(page, "Neue Verbindung").IsVisible || Action(page, "Duplizieren").IsVisible);
        Assert.False(Action(page, "Bearbeiten").IsEnabled || Action(page, "Löschen").IsEnabled || Action(page, "Übernehmen").IsEnabled);
        var sql = (ListBoxItem)window.Menu.Tree.List.ContainerFromIndex(window.Menu.Tree.Rows.ToList().FindIndex(row => row.Id == SampleData.MatgateSqlId) is >= 0 and var at ? at : throw new InvalidOperationException("not in the tree"))!;
        Assert.Equal(["Verbinden"], sql.ContextMenu!.ItemsSource!.OfType<MenuItem>().Select(item => (string)item.Header!));
        window.Close();
    }
}
