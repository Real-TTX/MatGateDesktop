using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Sessions;

namespace MatGate.Pages;

/// <summary>
/// The connections of a MatGate server, the same page as "Verbindungen" has for the own ones: "Verbindungen" of a server or one of its folders in the
/// menu opens it. At its title: Agent installieren (this computer). Toolbar: search, protocol, folder, sort + direction. Below: Verbinden (of an agent also Dateien, Terminal),
/// Neue Verbindung, Bearbeiten, Duplizieren, Übernehmen, Aktualisieren … Löschen (F2, Del) - each only as far as the server allows it.
/// </summary>
public sealed class ServerConnectionsPage : UserControl
{
    private const int PageSize = 50;
    private static readonly ConnectionSort[] Sorts = [ConnectionSort.Name, ConnectionSort.Host, ConnectionSort.Protocol];

    private readonly ListLayout<MatgateConnectionItem> _layout;
    private readonly ComboBox _protocol;
    private readonly ComboBox _folder;
    private readonly ComboBox _sort;
    private readonly ToggleButton _descending = new() { Padding = new Thickness(8, 4) };
    private readonly Button _connect = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _files = Ui.Button("folder", T("Dateien", "Files"));
    private readonly Button _terminal = Ui.Button("terminal", T("Terminal", "Terminal"));
    private readonly AgentSetupButton _agent = new();
    private readonly Button _new = Ui.Button("plus", T("Neue Verbindung", "New connection"));
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _duplicate = Ui.Button("copy", T("Duplizieren", "Duplicate"));
    private readonly Button _takeOver = Ui.Button("download", T("Übernehmen", "Take over"));
    private readonly Button _reload = Ui.Button("refresh", T("Aktualisieren", "Refresh"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private readonly ViewSwitch _view = new(SettingsService.Get().ConnectionsAsTiles);
    private Guid _accountId;
    private IReadOnlyList<string> _folders = [];
    private MatgateLibrary? _shown;
    private bool _wasLocked;
    private int _page;

    public ServerConnectionsPage()
    {
        _layout = new ListLayout<MatgateConnectionItem>(
            T("Verbindungen", "Connections"),
            T("Verbindungen auf dem MatGate-Server. Ein Doppelklick verbindet.", "Connections on the MatGate server. A double click connects."),
            T("Name, Adresse, Benutzer oder Notiz suchen", "Search name, address, user or note"),
            T("Verbindungen auf dem Server", "Connections on the server"),
            Item);
        _layout.HeadEnd = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _agent, _view } };
        _layout.ShowAs(_view.AsTiles, Item);
        _view.Changed += (_, _) =>
        {
            SettingsService.Remember(settings => settings with { ConnectionsAsTiles = _view.AsTiles });
            _layout.ShowAs(_view.AsTiles, Item);
        };
        _protocol = _layout.Toolbar.AddChoice(T("Protokoll", "Protocol"), [T("Alle Protokolle", "All protocols"), .. Protocols.MatgateFilterNames], 150);
        _folder = _layout.Toolbar.AddChoice(T("Ordner", "Folder"), [T("Alle Ordner", "All folders")], 130);
        _sort = _layout.Toolbar.AddChoice(T("Sortierung", "Sort"), [T("Nach Name", "By name"), T("Nach Adresse", "By address"), T("Nach Protokoll", "By protocol")], 150);
        _descending.Content = new MatIcon { Icon = "sort", Size = 16 };
        AutomationProperties.SetName(_descending, T("Absteigend sortieren", "Sort descending"));
        ToolTip.SetTip(_descending, T("Reihenfolge umkehren", "Reverse order"));
        _descending.IsCheckedChanged += (_, _) => Refresh();
        _layout.Toolbar.AddItem(_descending);
        _layout.Toolbar.Changed += (_, _) =>
        {
            _page = 0;
            Refresh();
        };
        _layout.PageChanged += (_, page) =>
        {
            _page = page;
            Refresh();
        };

        _layout.Actions.Children.AddRange([_connect, _files, _terminal, _new, _edit, _duplicate, _takeOver, _reload, _delete]);
        ActionBar.SetSeparated(_delete, true);
        ToolTip.SetTip(_takeOver, T("In die eigene Bibliothek übernehmen", "Take over into your own library"));
        _layout.UseKeys(_edit, _delete);
        _layout.SelectionChanged += (_, _) => ApplyButtons();
        _layout.ItemActivated += async (_, item) => await ConnectAsync(item);
        _connect.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } item)
            {
                await ConnectAsync(item);
            }
        };
        _files.Click += async (_, _) => await OpenServiceAsync(ConnectionKind.Files);
        _terminal.Click += async (_, _) => await OpenServiceAsync(ConnectionKind.Terminal);
        _agent.Told = _layout.Message.Show;
        _new.Click += (_, _) => New();
        _edit.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } item)
            {
                Ui.MainOf(this)?.ShowMatgateConnectionForm(_accountId, item.Id);
            }
        };
        _duplicate.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } item)
            {
                Ui.MainOf(this)?.DuplicateOnServer(_accountId, item);
            }
        };
        _takeOver.Click += (_, _) => TakeOver();
        _reload.Click += async (_, _) => await ReloadAsync();
        _delete.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } item)
            {
                await MatgateConnectionForm.DeleteAsync(this, _accountId, item, _layout.Message.Show);
            }
        };

        Content = _layout;
        Ui.WhileShown(this,
            () =>
            {
                SettingsService.Changed += OnSettingsChanged; // the library read again, signed in or out
                LibraryService.Changed += OnChanged; // taken over
                SessionHub.Changed += OnChanged; // "offen"
            },
            () =>
            {
                SettingsService.Changed -= OnSettingsChanged;
                LibraryService.Changed -= OnChanged;
                SessionHub.Changed -= OnChanged;
            },
            Refresh);
    }

    public ListBox List => _layout.List;

    public TextBox SearchBox => _layout.Toolbar.SearchBox;

    public InfoBar Message => _layout.Message;

    public string Title => _layout.Title;

    public ActionBar Actions => _layout.Actions;

    /// <summary>"Agent installieren" / "Agent entfernen" (this computer).</summary>
    public AgentSetupButton AgentButton => _agent;

    /// <summary>The server shown.</summary>
    public Guid AccountId => _accountId;

    /// <summary>The folder chosen in the toolbar ("Kunden/Müller GmbH"; empty: all): a new connection goes there.</summary>
    public string Folder => _folder.SelectedIndex > 0 && _folder.SelectedIndex <= _folders.Count ? _folders[_folder.SelectedIndex - 1] : "";

    public void ShowMessage(string text, InfoSeverity severity) => _layout.Message.Show(text, severity);

    /// <summary>Shows the connections of a server, of one folder when <paramref name="folder"/> is given.</summary>
    public void Load(Guid accountId, string folder = "")
    {
        if (_accountId != accountId)
        {
            _accountId = accountId;
            _layout.Toolbar.SearchBox.Text = "";
            _protocol.SelectedIndex = 0;
            _folder.SelectedIndex = 0;
        }

        _layout.Message.Hide();
        RefreshFolders();
        _folder.SelectedIndex = Math.Max(0, _folders.ToList().FindIndex(path => string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) + 1);
        _page = 0;
        Refresh();
    }

    public void Refresh()
    {
        if (_accountId == Guid.Empty)
        {
            return;
        }

        var account = MatgateService.Find(_accountId);
        var library = _shown = account is { IsSignedIn: true } ? MatgateService.Library(_accountId) : null;
        _layout.Title = account?.Name ?? T("Verbindungen", "Connections");
        _wasLocked = AccessPolicy.IsConfigurationLocked;
        _layout.ShowPolicy(_wasLocked ? ListLayout<MatgateConnectionItem>.LockedNote(T("Verbindungen", "connections")) : null);
        RefreshFolders();
        var result = MatgateService.Query(_accountId, new ConnectionQuery
        {
            Search = _layout.Toolbar.SearchText,
            Protocol = _protocol.SelectedIndex > 0 ? Protocols.MatgateFilter[_protocol.SelectedIndex - 1] : null,
            Sort = Sorts[Math.Max(0, _sort.SelectedIndex)],
            Descending = _descending.IsChecked == true,
            Page = _page + 1,
            PageSize = PageSize,
        }, Folder);
        _page = result.Page - 1;
        var all = library?.Connections.Count(item => item.ProtocolKind is not null) ?? 0;
        var count = result.Total == all ? (all == 1 ? T("1 Verbindung", "1 connection") : F("{0} Verbindungen", "{0} connections", all)) : F("{0} von {1} Verbindungen", "{0} of {1} connections", result.Total, all);
        var canCreate = MatgateService.CanCreate(_accountId);
        var empty = library is null ? new EmptyState("server", T("Noch nicht gelesen", "Not read yet"), T("„Aktualisieren“ holt die Verbindungen.", "“Refresh” fetches the connections."))
            : all == 0 ? new EmptyState("monitor", T("Noch keine Verbindung", "No connection yet"),
                canCreate ? T("Lege die erste auf dem Server an.", "Create the first one on the server.") : T("Der Server gibt dir keine Verbindungen.", "The server gives you no connections."), canCreate ? NewButton() : null)
            : new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Keine Verbindung passt zu Suche und Filter.", "No connection matches the search and filter."));
        _layout.Show(result.Items, item => item.Id, count, empty, _page, result.PageCount, result.Total, PageSize);
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("Neue Verbindung", "New connection"), "MatButton.Primary");
        button.Click += (_, _) => New();
        return button;
    }

    private void New() => Ui.MainOf(this)?.ShowMatgateConnectionForm(_accountId, null, Folder);

    private void RefreshFolders()
    {
        var chosen = Folder;
        _folders = MatgateService.FolderPaths(_accountId);
        var names = _folders.Select(path => path.Replace("/", " › ")).Prepend(T("Alle Ordner", "All folders")).ToList();
        if (_folder.ItemsSource is IReadOnlyList<string> current && current.SequenceEqual(names))
        {
            return;
        }

        _folder.ItemsSource = names;
        _folder.SelectedIndex = Math.Max(0, _folders.ToList().FindIndex(path => string.Equals(path, chosen, StringComparison.OrdinalIgnoreCase)) + 1);
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    // Settings change with every remembered window size: only a library read again (or gone) matters here.
    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(() =>
    {
        var library = MatgateService.Find(_accountId) is { IsSignedIn: true } ? MatgateService.Library(_accountId) : null;
        if (!ReferenceEquals(library, _shown) || _wasLocked != AccessPolicy.IsConfigurationLocked)
        {
            Refresh();
        }
    });

    private void ApplyButtons()
    {
        var item = _layout.SelectedItem;
        var canCreate = MatgateService.CanCreate(_accountId);
        _connect.IsEnabled = item?.ProtocolKind is { } kind && (!item.IsWatchOnly || kind.IsScreen());
        var isAgent = item?.ProtocolKind?.IsAgent() == true;
        _files.IsVisible = _terminal.IsVisible = isAgent && item is { IsWatchOnly: false };
        _agent.Load(_accountId);
        _new.IsVisible = canCreate;
        _duplicate.IsVisible = canCreate && !isAgent; // an agent is one computer, and stays on its server
        _takeOver.IsVisible = !isAgent;
        _duplicate.IsEnabled = item is { IsWatchOnly: false };
        _edit.IsEnabled = item is not null && MatgateService.CanEdit(item);
        _delete.IsEnabled = item is not null && MatgateService.CanDelete(item);
        _takeOver.IsEnabled = item is { IsWatchOnly: false } && !AccessPolicy.IsConfigurationLocked && MatgateService.TakenOver(_accountId, item.Id) is null;
        _reload.IsEnabled = MatgateService.Find(_accountId)?.IsSignedIn == true;
    }

    private async Task OpenServiceAsync(ConnectionKind service)
    {
        if (_layout.SelectedItem is { } item)
        {
            await ConnectAsync(item, service);
        }
    }

    private async Task ConnectAsync(MatgateConnectionItem item, ConnectionKind? service = null)
    {
        try
        {
            await SessionLauncher.OpenAsync(MatgateService.TakenOver(_accountId, item.Id) ?? MatgateService.AsConnection(_accountId, item), Ui.WindowOf(this), service);
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void TakeOver()
    {
        if (_layout.SelectedItem is not { } item)
        {
            return;
        }

        try
        {
            var connection = MatgateService.TakeOver(_accountId, item.Id);
            _layout.Message.Show(F("„{0}“ steht jetzt in der eigenen Bibliothek.", "“{0}” is now in your own library.", connection.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task ReloadAsync()
    {
        try
        {
            await MatgateService.RefreshLibraryAsync(_accountId);
            _layout.Message.Hide();
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private Control Item(MatgateConnectionItem item)
    {
        var tiles = _view.AsTiles;
        var text = item.IsWatchOnly ? T("Ansehen", "View") : T("Verbinden", "Connect");
        var icon = item.IsWatchOnly ? "eye" : "play";
        var connect = tiles
            ? new Button { Padding = new Thickness(6), Content = new MatIcon { Icon = icon, Size = 16 } }.Themed("MatButton.Ghost")
            : Ui.Button(icon, text);
        AutomationProperties.SetName(connect, F("{0} verbinden", "Connect {0}", item.Name));
        if (tiles)
        {
            ToolTip.SetTip(connect, text);
        }

        connect.MinWidth = tiles ? 0 : 128; // "Verbinden" and "Ansehen" equally wide: the columns before them stay in line
        connect.VerticalAlignment = VerticalAlignment.Center;
        connect.Margin = new Thickness(tiles ? 0 : 8, 0, 0, 0);
        connect.Click += async (_, e) =>
        {
            e.Handled = true;
            await ConnectAsync(item);
        };
        return tiles ? ConnectionCards.Tile(item, connect) : ConnectionCards.Row(item, connect);
    }
}
