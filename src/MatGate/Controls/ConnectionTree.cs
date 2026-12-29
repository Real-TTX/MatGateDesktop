using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MatDesktop;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Pages;
using MatGate.Sessions;

namespace MatGate.Controls;

/// <summary>
/// The library as a tree, the upper part of MatGate's menu (<see cref="LibraryNav"/>): folders (open and closed like in Explorer, the number of
/// connections beside a folder) with their connections, the ones without a folder below them. A click on a folder shows its connections
/// (<see cref="FolderChosen"/>) and opens it, the chevron opens and closes it; a double click (or Enter) connects; the right mouse button has what
/// the item can do, F2 edits and Del deletes. The folders and connections of a MatGate server have the same, as far as the server allows it
/// (their folders open <see cref="ServerConnectionsPage"/>). Search above, "Neue Verbindung" and "Neuer Ordner" in its head (in the chosen folder), <see cref="Above"/> between the
/// search and the tree. The open folders are remembered (<see cref="SettingsService.Remember"/>). Several trees may exist (no static state).
/// </summary>
public sealed class ConnectionTree : UserControl
{
    private const double Indent = 16;

    private readonly TextBox _search = new() { Watermark = T("Bibliothek durchsuchen", "Search library") };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private readonly Button _newConnection = IconButton("plus", T("Neue Verbindung", "New connection"));
    private readonly Button _newFolder = IconButton("folder", T("Neuer Ordner", "New folder"));
    private readonly TextBlock _empty = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8), IsVisible = false };
    private readonly HashSet<Guid> _expanded;
    private IReadOnlyList<LibraryTreeRow> _rows = [];
    private string _matgateKey = "";

    public ConnectionTree()
    {
        _expanded = [.. SettingsService.Get().ExpandedFolders];
        _search.Themed("MatSearchBox");
        _empty.Themed("MatText.Muted");
        _list.Themed("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatChoiceRow");
        _list.ContainerPrepared += (_, e) =>
        {
            // A tree row is lower than a choice and sits closer to the next one.
            if (e.Container is ListBoxItem item && item.Content is Control row && row.Tag is LibraryTreeRow data)
            {
                item.MinHeight = 30;
                item.Margin = new Thickness(0, 0, 0, 1);
                item.Padding = new Thickness(6, 0);
                item.ContextMenu = data.Section is null && !data.IsAddServer ? MenuOf(data) : null;

                // The head of a part is a label: not chosen, not clicked.
                item.IsHitTestVisible = data.Section is null;
                item.Focusable = data.Section is null;

                AutomationProperties.SetName(item, data switch
                {
                    { Source: { } source } => data.HasQueueCount
                        ? F("{0} {1}, {2} wartend", "{0} {1}, {2} waiting", ServerSources.DisplayKind(source), data.Name, data.Count)
                        : $"{ServerSources.DisplayKind(source)} {data.Name}",
                    { DeskView: DeskView.Queue, HasQueueCount: true } => F("Warteschlange, {0} wartend", "Waiting queue, {0} waiting", data.Count),
                    { IsFolder: true } => F("Ordner {0}, {1} Verbindung(en)", data.Count == 1 ? "Folder {0}, {1} connection" : "Folder {0}, {1} connections", data.Name, data.Count),
                    _ => data.Name,
                });
            }
        };
        AutomationProperties.SetName(_list, T("Bibliothek", "Library"));
        _list.Tapped += (_, e) =>
        {
            switch (RowAt(e.Source))
            {
                case { DeskView: { } view, SourceId: { } sourceId }:
                    Ui.MainOf(this)?.ShowDeskView(sourceId, view);
                    return;
                case { IsAddServer: true }:
                    Ui.MainOf(this)?.ShowServerForm(null);
                    return;
            }

            if (RowAt(e.Source) is not { IsFolder: true } row || _list.ContainerFromIndex(IndexOf(row.Id)) is not ListBoxItem { Content: Control content })
            {
                return;
            }

            // The chevron opens and closes; the rest of the row shows the folder - an own one, one of a server, a server's "Verbindungen" - or the
            // server's page, and opens it.
            var onChevron = e.GetPosition(content).X < (row.Depth * Indent) + 18;
            if (onChevron || !row.IsExpanded)
            {
                Toggle(row);
            }

            if (onChevron)
            {
                return;
            }

            if (row.Folder is { } folder)
            {
                FolderChosen?.Invoke(this, folder.Id);
            }
            else if (row.Source is { } source)
            {
                Ui.MainOf(this)?.ShowServerForm(source.Id);
            }
            else if (row.MatgateAccountId is { } accountId)
            {
                Ui.MainOf(this)?.ShowServerConnections(accountId, row.MatgatePath);
            }
        };
        _list.DoubleTapped += async (_, e) =>
        {
            switch (RowAt(e.Source))
            {
                case { Connection: { } connection }:
                    await ConnectAsync(connection);
                    break;
                case { MatgateItem: { } item, MatgateAccountId: { } account }:
                    await ConnectAsync(account, item);
                    break;
            }
        };
        // Tunnel: the list itself would take Left / Right before a bubbling handler sees them.
        _list.AddHandler(KeyDownEvent, async (_, e) => await OnKeyAsync(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _search.TextChanged += (_, _) => Refresh();
        _newConnection.Click += (_, _) => NewConnection();
        _newFolder.Click += (_, _) => Ui.MainOf(this)?.ShowFolderForm(null, SelectedFolder);

        var title = Ui.Text(T("Bibliothek", "Library"), "MatText.SectionTitle");
        title.VerticalAlignment = VerticalAlignment.Center;
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(8, 0, 0, 10) };
        head.Children.Add(title);
        head.Children.Add(Ui.Cell(_newConnection, 0, 1));
        head.Children.Add(Ui.Cell(_newFolder, 0, 2));

        var top = new StackPanel { Children = { head, _search, Above, _empty }, Margin = new Thickness(0, 0, 0, 6) };
        var dock = new DockPanel();
        dock.Children.Add(Ui.Docked(top, Dock.Top));
        dock.Children.Add(_list);
        Content = dock;

        Ui.WhileShown(
            this,
            () =>
            {
                LibraryService.Changed += OnChanged;
                ServerSources.Changed += OnChanged;
                SettingsService.Changed += OnSettingsChanged;
            },
            () =>
            {
                LibraryService.Changed -= OnChanged;
                ServerSources.Changed -= OnChanged;
                SettingsService.Changed -= OnSettingsChanged;
            },
            Refresh);
    }

    /// <summary>A folder was clicked: show its connections.</summary>
    public event EventHandler<Guid>? FolderChosen;

    /// <summary>What stands between the search and the tree ("Alle Verbindungen" of the menu).</summary>
    public ContentControl Above { get; } = new() { Margin = new Thickness(0, 10, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch };

    public TextBox SearchBox => _search;

    public ListBox List => _list;

    public Button NewConnectionButton => _newConnection;

    public Button NewFolderButton => _newFolder;

    /// <summary>The rows that show now, in their order.</summary>
    public IReadOnlyList<LibraryTreeRow> Rows => _rows;

    /// <summary>The chosen item (a folder or a connection), or null.</summary>
    public LibraryTreeRow? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _rows.Count ? _rows[_list.SelectedIndex] : null;

    /// <summary>The chosen folder, or the folder of the chosen connection: where something new goes.</summary>
    private Guid? SelectedFolder => Selected switch
    {
        { Folder: { } folder } => folder.Id,
        { Connection: { } connection } => connection.FolderId,
        _ => null,
    };

    /// <summary>"Neue Verbindung" goes where the chosen item is: into its folder, on this computer or on its server (when that allows it).</summary>
    private void NewConnection()
    {
        var account = Selected?.MatgateAccountId ?? Selected?.Matgate?.Id;
        if (Selected is { } row && account is { } accountId && MatgateService.CanCreate(accountId))
        {
            Ui.MainOf(this)?.ShowMatgateConnectionForm(accountId, null, row.MatgateItem?.Folder ?? row.MatgatePath);
            return;
        }

        Ui.MainOf(this)?.ShowConnectionForm(null, SelectedFolder);
    }

    /// <summary>Opens or closes a folder.</summary>
    public void Toggle(LibraryTreeRow row)
    {
        if (!row.IsFolder || !row.HasChildren || _search.Text?.Trim().Length > 0)
        {
            return;
        }

        if (!_expanded.Remove(row.Id))
        {
            _expanded.Add(row.Id);
        }

        RememberExpanded();
        Refresh(row.Id);
    }

    /// <summary>Opens the folders above a connection and chooses it (a form of it was opened).</summary>
    public void Reveal(Guid connectionId)
    {
        if (LibraryService.FindConnection(connectionId) is not { } connection)
        {
            return;
        }

        if (LibraryService.FolderChain(connection.FolderId).Count(_expanded.Add) > 0)
        {
            RememberExpanded();
        }

        Refresh(connectionId);
    }

    public void Refresh() => Refresh(Selected?.Id);

    /// <summary>Nothing chosen in the tree ("Alle Verbindungen" or another page is the current one).</summary>
    public void ClearSelection() => _list.SelectedIndex = -1;

    /// <summary>Chooses a folder (opened from elsewhere, e.g. "Verbindungen zeigen" of the folder page).</summary>
    public void Choose(Guid folderId)
    {
        if (LibraryService.FolderChain(LibraryService.FindFolder(folderId)?.ParentId).Count(_expanded.Add) > 0)
        {
            RememberExpanded();
        }

        Refresh(folderId);
    }

    /// <summary>Chooses a page of a desk server (opened from elsewhere): its server opens.</summary>
    public void ChooseDeskView(Guid sourceId, DeskView view)
    {
        if (_expanded.Add(sourceId))
        {
            RememberExpanded();
        }

        Refresh(LibraryTreeRow.DeskViewId(sourceId, view));
    }

    /// <summary>Opens a MatGate server down to one of its folders and chooses it ("Verbindungen" without one), or the connection <paramref name="connectionId"/> in it.</summary>
    public void ChooseServer(Guid accountId, string folder, Guid? connectionId = null)
    {
        var root = LibraryTreeRow.LibraryRootId(accountId);
        var chain = new List<Guid> { ServerSources.Find(accountId)?.Id ?? accountId, root };
        var path = "";
        foreach (var name in folder.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            path = path.Length > 0 ? path + "/" + name : name;
            chain.Add(LibraryTreeRow.MatgateFolderId(accountId, path));
        }

        // The chosen one itself stays as it is, open or closed.
        var chosen = connectionId ?? chain[^1];
        if (chain.Where(id => id != chosen).Count(_expanded.Add) > 0)
        {
            RememberExpanded();
        }

        Refresh(chosen);
    }

    private int IndexOf(Guid id) => _rows.ToList().FindIndex(row => row.Id == id);

    private void Refresh(Guid? select)
    {
        var search = _search.Text ?? "";
        _rows = LibraryService.Tree(search, _expanded);
        _list.ItemsSource = _rows.Select(Row).ToList();
        var index = select is { } id ? _rows.ToList().FindIndex(row => row.Id == id) : -1;
        _list.SelectedIndex = index;
        if (index >= 0)
        {
            _list.ScrollIntoView(index);
        }

        var locked = AccessPolicy.IsConfigurationLocked;
        _newConnection.IsVisible = !locked;
        _newFolder.IsVisible = !locked;
        _empty.IsVisible = _rows.Count == 0;
        _empty.Text = search.Trim().Length > 0 ? T("Nichts gefunden.", "Nothing found.") : T("Noch keine Verbindungen. Lege mit + die erste an.", "No connections yet. Create the first one with +.");
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    /// <summary>A server added, signed in or out, renamed or its library read again: the tree follows (not for every remembered window size).</summary>
    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        var key = string.Join("|", settings.MatgateAccounts.Select(account => $"{account.Id}:{account.Name}:{account.ServerUrl}:{account.IsSignedIn}:{account.LibraryFetched:O}")
            .Concat(settings.DeskAccounts.Select(account => $"{account.Id}:{account.Name}:{account.ServerUrl}:{account.Kind}:{account.IsSignedIn}")));
        if (key != _matgateKey)
        {
            _matgateKey = key;
            Ui.Post(Refresh);
        }
    }

    private void RememberExpanded()
    {
        SettingsService.Remember(current => current with { ExpandedFolders = [.. _expanded] });
    }

    private LibraryTreeRow? RowAt(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ListBoxItem { Content: Control { Tag: LibraryTreeRow row } })
            {
                return row;
            }

            if (visual == _list)
            {
                return null;
            }
        }

        return null;
    }

    private async Task OnKeyAsync(KeyEventArgs e)
    {
        if (Selected is not { } row)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Right when row is { IsFolder: true, HasChildren: true, IsExpanded: false }:
            case Key.Left when row is { IsFolder: true, IsExpanded: true }:
                e.Handled = true;
                Toggle(row);
                break;
            case Key.Left when row.Depth > 0:
                // To the folder above.
                e.Handled = true;
                var index = _list.SelectedIndex;
                while (--index >= 0 && _rows[index].Depth >= row.Depth)
                {
                }

                _list.SelectedIndex = Math.Max(0, index);
                (_list.ContainerFromIndex(_list.SelectedIndex) as ListBoxItem)?.Focus(NavigationMethod.Directional);
                break;
            case Key.Enter or Key.Space when row.IsFolder:
                e.Handled = true;
                Toggle(row);
                break;
            case Key.Enter when row.Connection is { } connection:
                e.Handled = true;
                await ConnectAsync(connection);
                break;
            case Key.Enter when row is { MatgateItem: { } item, MatgateAccountId: { } account }:
                e.Handled = true;
                await ConnectAsync(account, item);
                break;
            case Key.Enter when row is { DeskView: { } view, SourceId: { } sourceId }:
                e.Handled = true;
                Ui.MainOf(this)?.ShowDeskView(sourceId, view);
                break;
            case Key.Enter when row.IsAddServer:
                e.Handled = true;
                Ui.MainOf(this)?.ShowServerForm(null);
                break;
            case Key.F2 when !AccessPolicy.IsConfigurationLocked && (row.Folder is not null || row.Connection is not null || row.Source is not null || (row.MatgateItem is { } own && MatgateService.CanEdit(own))):
                e.Handled = true;
                Edit(row);
                break;
            case var _ when Ui.IsDelete(e) && !AccessPolicy.IsConfigurationLocked && (row.Folder is not null || row.Connection is not null || (row.MatgateItem is { } gone && MatgateService.CanDelete(gone))):
                e.Handled = true;
                await DeleteAsync(row);
                break;
        }
    }

    private void Edit(LibraryTreeRow row)
    {
        var main = Ui.MainOf(this);
        switch (row)
        {
            case { Folder: { } folder }:
                main?.ShowFolderForm(folder.Id);
                break;
            case { Connection: { } connection }:
                main?.ShowConnectionForm(connection.Id);
                break;
            case { Source: { } source }:
                main?.ShowServerForm(source.Id);
                break;
            case { MatgateItem: { } item, MatgateAccountId: { } accountId }:
                main?.ShowMatgateConnectionForm(accountId, item.Id);
                break;
        }
    }

    private async Task DeleteAsync(LibraryTreeRow row)
    {
        switch (row)
        {
            case { Folder: { } folder }:
                await FolderForm.DeleteAsync(this, folder, Show);
                break;
            case { Connection: { } connection }:
                await ConnectionForm.DeleteAsync(this, connection, Show);
                break;
            case { MatgateItem: { } item, MatgateAccountId: { } accountId }:
                await MatgateConnectionForm.DeleteAsync(this, accountId, item, (text, severity) =>
                {
                    Ui.MainOf(this)?.ShowServerConnections(accountId, item.Folder);
                    Ui.MainOf(this)?.ServerConnectionsPage.ShowMessage(text, severity);
                });
                break;
        }
    }

    private async Task ConnectAsync(RemoteConnection connection)
    {
        try
        {
            await SessionLauncher.OpenAsync(connection, Ui.WindowOf(this));
        }
        catch (BusinessException exception)
        {
            Ui.MainOf(this)?.ShowConnections();
            Ui.MainOf(this)?.ConnectionsPage.ShowMessage(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>A connection of a Matgate, straight from its library (the own one taken over from it, if there is one).</summary>
    private async Task ConnectAsync(Guid accountId, MatgateConnectionItem item, ConnectionKind? service = null)
    {
        try
        {
            await SessionLauncher.OpenAsync(MatgateService.TakenOver(accountId, item.Id) ?? MatgateService.AsConnection(accountId, item), Ui.WindowOf(this), service);
        }
        catch (BusinessException exception)
        {
            Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task RefreshMatgateAsync(Guid accountId)
    {
        try
        {
            await MatgateService.RefreshLibraryAsync(accountId);
        }
        catch (BusinessException exception)
        {
            Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>A server again: its library and its waiting queue.</summary>
    private async Task RefreshSourceAsync(ServerSource source)
    {
        if (source is { HasLibrary: true, Matgate: { } account })
        {
            await RefreshMatgateAsync(account.Id);
        }

        if (source.HasDesk)
        {
            await RefreshQueueAsync(source.Id);
        }
    }

    private async Task RefreshQueueAsync(Guid sourceId)
    {
        try
        {
            await ServerSources.RefreshQueueAsync(sourceId);
        }
        catch (BusinessException exception)
        {
            Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task SignInAsync(ServerSource source)
    {
        Ui.MainOf(this)?.ShowServerForm(source.Id);
        if (Ui.MainOf(this)?.ServerForm is { } form)
        {
            await form.SignInAsync();
        }
    }

    /// <summary>The icon of a page of a desk server.</summary>
    public static string DeskViewIcon(DeskView view) => view switch
    {
        DeskView.NewConnection => "plus",
        DeskView.Queue => "clock",
        DeskView.Computers => "monitor",
        _ => "mail",
    };

    /// <summary>What the right mouse button offers for a folder or a connection, of the own library or of a Matgate.</summary>
    private ContextMenu MenuOf(LibraryTreeRow row)
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        var main = () => Ui.MainOf(this);
        var items = new List<Control>();
        if (row.Folder is { } folder)
        {
            items.Add(Item("monitor", T("Verbindungen zeigen", "Show connections"), () => FolderChosen?.Invoke(this, folder.Id)));
            if (!locked)
            {
                items.Add(Item("plus", T("Neue Verbindung hier", "New connection here"), () => main()?.ShowConnectionForm(null, folder.Id)));
                items.Add(Item("folder", T("Neuer Unterordner", "New subfolder"), () => main()?.ShowFolderForm(null, folder.Id)));
                items.Add(new Separator());
                items.Add(Item("edit", T("Ordner bearbeiten", "Edit folder"), () => main()?.ShowFolderForm(folder.Id)));
                items.Add(Item("trash", T("Ordner löschen …", "Delete folder …"), async () => await DeleteAsync(row)));
            }
        }
        else if (row.Connection is { } connection)
        {
            items.Add(Item("play", T("Verbinden", "Connect"), async () => await ConnectAsync(connection)));
            if (!locked)
            {
                items.Add(Item("edit", T("Bearbeiten", "Edit"), () => main()?.ShowConnectionForm(connection.Id)));
                items.Add(Item("copy", T("Duplizieren", "Duplicate"), async () =>
                {
                    await SshKeys.UnlockAsync(connection.Id);
                    Run(() => main()?.ShowConnectionForm(LibraryService.DuplicateConnection(connection.Id).Id));
                }));
                items.Add(Item("star", connection.IsFavorite ? T("Aus den Favoriten nehmen", "Remove from favorites") : T("Zu den Favoriten", "Add to favorites"),
                    () => Run(() => LibraryService.SetFavorite(connection.Id, !connection.IsFavorite))));
                items.Add(new Separator());
                items.Add(Item("trash", T("Löschen …", "Delete …"), async () => await DeleteAsync(row)));
            }
        }

        else if (row.Source is { } source)
        {
            if (source.HasLibrary || source.HasDesk)
            {
                items.Add(Item("refresh", T("Aktualisieren", "Refresh"), async () => await RefreshSourceAsync(source)));
            }

            if (source is { HasLibrary: true, Matgate: { } account })
            {
                items.Add(Item("monitor", T("Verbindungen zeigen", "Show connections"), () => main()?.ShowServerConnections(account.Id)));
                if (MatgateService.CanCreate(account.Id))
                {
                    items.Add(Item("plus", T("Neue Verbindung hier", "New connection here"), () => main()?.ShowMatgateConnectionForm(account.Id, null)));
                }

                if (AgentSetup.IsOffered(account.Id))
                {
                    items.Add(Item(AgentSetupButton.Icon, T("Agent installieren …", "Install agent …"), async () =>
                    {
                        main()?.ShowServerConnections(account.Id);
                        await (main()?.ServerConnectionsPage.AgentButton.RunAsync() ?? Task.CompletedTask);
                    }));
                }
            }

            if (source.HasDesk)
            {
                items.Add(Item("share", T("Neue Verbindung (Desk-ID) …", "New connection (Desk ID) …"), () => main()?.ShowDeskView(source.Id, DeskView.NewConnection)));
            }

            if (!source.IsSignedIn && !AccessPolicy.IsMatgateDisabled)
            {
                items.Add(Item("login", T("Anmelden", "Sign in"), async () => await SignInAsync(source)));
            }

            if (items.Count > 0)
            {
                items.Add(new Separator());
            }

            items.Add(Item("server", T("Server öffnen", "Open server"), () => main()?.ShowServerForm(source.Id)));
        }
        else if (row is { DeskView: { } view, SourceId: { } sourceId })
        {
            items.Add(Item(DeskViewIcon(view), T("Öffnen", "Open"), () => main()?.ShowDeskView(sourceId, view)));
            if (view == DeskView.Queue)
            {
                items.Add(Item("refresh", T("Aktualisieren", "Refresh"), async () => await RefreshQueueAsync(sourceId)));
            }
        }
        else if (row is { MatgateItem: { } item, MatgateAccountId: { } accountId })
        {
            items.Add(Item(item.IsWatchOnly ? "eye" : "play", item.IsWatchOnly ? T("Ansehen", "View") : T("Verbinden", "Connect"), async () => await ConnectAsync(accountId, item)));
            var isAgent = item.ProtocolKind?.IsAgent() == true;
            if (isAgent && !item.IsWatchOnly)
            {
                items.Add(Item("folder", T("Dateien", "Files"), async () => await ConnectAsync(accountId, item, ConnectionKind.Files)));
                items.Add(Item("terminal", T("Terminal", "Terminal"), async () => await ConnectAsync(accountId, item, ConnectionKind.Terminal)));
            }

            if (MatgateService.CanEdit(item))
            {
                items.Add(Item("edit", T("Bearbeiten", "Edit"), () => Edit(row)));
            }

            if (!item.IsWatchOnly && !isAgent && MatgateService.CanCreate(accountId))
            {
                items.Add(Item("copy", T("Duplizieren", "Duplicate"), () => main()?.DuplicateOnServer(accountId, item)));
            }

            if (!locked && !item.IsWatchOnly && !isAgent && MatgateService.TakenOver(accountId, item.Id) is null)
            {
                items.Add(Item("download", T("In die eigene Bibliothek übernehmen", "Take over into your own library"), () => Run(() => MatgateService.TakeOver(accountId, item.Id))));
            }

            if (MatgateService.CanDelete(item))
            {
                items.Add(new Separator());
                items.Add(Item("trash", T("Löschen …", "Delete …"), async () => await DeleteAsync(row)));
            }
        }
        else if (row.MatgateAccountId is { } folderAccount)
        {
            items.Add(Item("monitor", T("Verbindungen zeigen", "Show connections"), () => main()?.ShowServerConnections(folderAccount, row.MatgatePath)));
            if (MatgateService.CanCreate(folderAccount))
            {
                items.Add(Item("plus", T("Neue Verbindung hier", "New connection here"), () => main()?.ShowMatgateConnectionForm(folderAccount, null, row.MatgatePath)));
            }

            items.Add(Item("refresh", T("Aktualisieren", "Refresh"), async () => await RefreshMatgateAsync(folderAccount)));
        }

        return new ContextMenu { ItemsSource = items };
    }

    private void Show(string text, InfoSeverity severity)
    {
        Ui.MainOf(this)?.ShowConnections();
        Ui.MainOf(this)?.ConnectionsPage.ShowMessage(text, severity);
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (BusinessException exception)
        {
            Show(exception.Message, InfoSeverity.Error);
        }
    }

    private static MenuItem Item(string icon, string text, Action click)
    {
        var item = new MenuItem { Header = text, Icon = new MatIcon { Icon = icon, Size = 16 } };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>
    /// A row: the indent of its depth, the chevron of a folder, its icon, the name and (folder) the number, (connection) the star, (waiting queue, server)
    /// the computers waiting. The head of a part is a small title.
    /// </summary>
    private Control Row(LibraryTreeRow row)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto"), Tag = row };
        if (row.Section is not null)
        {
            var head = Ui.Text(row.Name.ToUpper(System.Globalization.CultureInfo.CurrentCulture), "MatText.Faint", MatTokens.Type.FsSm, FontWeight.SemiBold);
            head.VerticalAlignment = VerticalAlignment.Center;
            head.Margin = new Thickness(2, 10, 0, 0);
            grid.Children.Add(Ui.Cell(head, 0, 3));
            return grid;
        }

        grid.Children.Add(new Border { Width = row.Depth * Indent });
        if (row.IsFolder && row.HasChildren)
        {
            grid.Children.Add(Ui.Cell(new MatIcon { Icon = row.IsExpanded ? "chevron-down" : "chevron-right", Size = 14, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }, 0, 1));
        }
        else
        {
            grid.Children.Add(Ui.Cell(new Border { Width = 18 }, 0, 1));
        }

        var icon = row switch
        {
            { Source.Kind: ServerSourceKind.Matgate } => "server",
            { Source: not null } => "share",
            { DeskView: { } view } => DeskViewIcon(view),
            { IsAddServer: true } => "plus",
            { IsLibraryRoot: true } => "list",
            { IsFolder: true } => row.IsExpanded ? "folder-open" : "folder",
            _ => "monitor",
        };
        Control sign = (row.Connection?.Protocol ?? row.MatgateItem?.ProtocolKind) is { } kind ? new KindSign(kind, 18) : new MatIcon { Icon = icon, Size = 16, Margin = new Thickness(1, 0) };
        grid.Children.Add(Ui.Cell(new Border { Child = sign, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center }, 0, 2));
        var name = new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (row.IsAddServer || row.Source is { IsSignedIn: false })
        {
            name.Themed("MatText.Muted");
        }

        grid.Children.Add(Ui.Cell(name, 0, 3));

        if ((row.Source is not null || row.DeskView == DeskView.Queue) && row.HasQueueCount && (row.Count > 0 || row.DeskView == DeskView.Queue))
        {
            grid.Children.Add(Ui.Cell(Badge(row.Count), 0, 4));
        }
        else if (row.IsFolder && row.Source is null)
        {
            var count = Ui.Text(row.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), "MatText.Faint");
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = new Thickness(8, 0, 2, 0);
            grid.Children.Add(Ui.Cell(count, 0, 4));
        }
        else if (row.Connection is { IsFavorite: true })
        {
            grid.Children.Add(Ui.Cell(new MatIcon { Icon = "star", Size = 12, IsFilled = true, Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center }, 0, 4));
        }
        else if (row.MatgateItem is { IsWatchOnly: true })
        {
            grid.Children.Add(Ui.Cell(new MatIcon { Icon = "eye", Size = 14, Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center }, 0, 4));
        }
        else if (row.Source is { IsSignedIn: false })
        {
            grid.Children.Add(Ui.Cell(new MatIcon { Icon = "login", Size = 14, Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center }, 0, 4));
        }

        if (row.Connection is { } connection)
        {
            ToolTip.SetTip(grid, string.Join("\n", new[] { Protocols.Address(connection), connection.Notes }.Where(text => text.Length > 0)));
        }
        else if (row.MatgateItem is { } item)
        {
            var address = item.Port > 0 ? $"{item.Host}:{item.Port}" : item.Host;
            var how = item switch
            {
                { IsWatchOnly: true } => T("Nur ansehen – als Sitzung auf dem MatGate-Server", "View only – as a session on the MatGate server"),
                { HasStoredLogin: true } => T("Der MatGate-Server meldet sich an – die Sitzung läuft dort", "The MatGate server signs in – the session runs there"),
                _ => T("Über den MatGate-Server", "Via the MatGate server"),
            };
            ToolTip.SetTip(grid, string.Join("\n", new[] { address, how, item.Notes }.Where(text => text.Length > 0)));
        }
        else if (row.Source is { } source)
        {
            var state = source switch
            {
                { IsSignedIn: true } => F("angemeldet als {0}", "signed in as {0}", source.DisplayName),
                { IsPartlySignedIn: true } => T("nicht ganz angemeldet – „Anmelden“ holt den Rest", "not fully signed in – “Sign in” does the rest"),
                _ => T("nicht angemeldet", "not signed in"),
            };
            ToolTip.SetTip(grid, $"{ServerSources.DisplayKind(source)} · {source.ServerUrl}\n{state}");
        }

        return grid;
    }

    /// <summary>The number of computers waiting: a pill in the accent colour when there are any.</summary>
    private static Control Badge(int count)
    {
        var text = new TextBlock { Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture), FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border { CornerRadius = new CornerRadius(999), Padding = new Thickness(7, 1), Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, Child = text };
        if (count > 0)
        {
            badge.Use(Border.BackgroundProperty, "Mat.AccentSoft");
            text.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        }
        else
        {
            text.Themed("MatText.Faint");
        }

        return badge;
    }

    private static Button IconButton(string icon, string name)
    {
        var button = new Button { Padding = new Thickness(6), Content = new MatIcon { Icon = icon, Size = 16 } }.Themed("MatButton.Icon");
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }
}
