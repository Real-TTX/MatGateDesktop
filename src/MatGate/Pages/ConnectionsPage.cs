using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;
using MatGate.Sessions;

namespace MatGate.Pages;

/// <summary>
/// "Verbindungen": every connection as a compact line or a tile ("Liste | Kacheln") - protocol tile, name, address, user, kind, folder,
/// last use, a star for favourites and "Verbinden". Toolbar: search, protocol, folder, favourites, sort + direction. Below: Verbinden, Neue Verbindung,
/// Bearbeiten, Duplizieren, Importieren, Exportieren … Löschen (F2, Del); the pager at the right. The connections of a server: <see cref="ServerConnectionsPage"/>.
/// </summary>
public sealed class ConnectionsPage : UserControl
{
    private const int PageSize = 50;
    private static readonly ConnectionSort[] Sorts = [ConnectionSort.Name, ConnectionSort.LastUsed, ConnectionSort.Host, ConnectionSort.Protocol];

    private readonly ListLayout<RemoteConnection> _layout;
    private readonly ComboBox _protocol;
    private readonly ComboBox _folder;
    private readonly ComboBox _sort;
    private readonly CheckBox _favorites;
    private readonly ToggleButton _descending = new() { Padding = new Thickness(8, 4) };
    private readonly Button _connect = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _new = Ui.Button("plus", T("Neue Verbindung", "New connection"));
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _duplicate = Ui.Button("copy", T("Duplizieren", "Duplicate"));
    private readonly Button _import = Ui.Button("download", T("Importieren", "Import"));
    private readonly Button _export = Ui.Button("upload", T("Exportieren", "Export"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private readonly ViewSwitch _view = new(SettingsService.Get().ConnectionsAsTiles);
    private IReadOnlyList<RemoteFolder> _folders = [];
    private int _page;

    public ConnectionsPage()
    {
        _layout = new ListLayout<RemoteConnection>(
            T("Verbindungen", "Connections"),
            T("Ein Doppelklick verbindet.", "A double click connects."),
            T("Name, Adresse, Benutzer, Notiz oder Schlagwort suchen", "Search name, address, user, note or tag"),
            T("Verbindungen", "Connections"),
            Item);
        _layout.HeadEnd = _view;
        _layout.ShowAs(_view.AsTiles, Item);
        _view.Changed += (_, _) =>
        {
            SettingsService.Remember(settings => settings with { ConnectionsAsTiles = _view.AsTiles });
            _layout.ShowAs(_view.AsTiles, Item);
        };
        _protocol = _layout.Toolbar.AddChoice(T("Protokoll", "Protocol"), [T("Alle Protokolle", "All protocols"), .. Protocols.Names], 150);
        _folder = _layout.Toolbar.AddChoice(T("Ordner", "Folder"), [T("Alle Ordner", "All folders")], 130);
        _sort = _layout.Toolbar.AddChoice(T("Sortierung", "Sort"), [T("Nach Name", "By name"), T("Zuletzt verwendet", "Recent"), T("Nach Adresse", "By address"), T("Nach Protokoll", "By protocol")], 150);
        _descending.Content = new MatIcon { Icon = "sort", Size = 16 };
        AutomationProperties.SetName(_descending, T("Absteigend sortieren", "Sort descending"));
        ToolTip.SetTip(_descending, T("Reihenfolge umkehren", "Reverse order"));
        _descending.IsCheckedChanged += (_, _) => Refresh();
        _layout.Toolbar.AddItem(_descending);
        _favorites = _layout.Toolbar.AddSwitch(T("Nur Favoriten", "Favorites only"));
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

        _layout.Actions.Children.AddRange([_connect, _new, _edit, _duplicate, _import, _export, _delete]);
        ActionBar.SetSeparated(_delete, true);
        _layout.UseKeys(_edit, _delete);
        _layout.SelectionChanged += (_, _) => ApplyButtons();
        _layout.ItemActivated += async (_, connection) => await ConnectAsync(connection);
        _connect.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } connection)
            {
                await ConnectAsync(connection);
            }
        };
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowConnectionForm(null, FolderFilter);
        _edit.Click += (_, _) => Edit();
        _duplicate.Click += async (_, _) => await DuplicateAsync();
        _import.Click += async (_, _) => await ImportAsync();
        _export.Click += async (_, _) => await ExportAsync();
        _delete.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } connection)
            {
                await ConnectionForm.DeleteAsync(this, connection, _layout.Message.Show);
            }
        };

        Content = _layout;
        Ui.WhileShown(this,
            () =>
            {
                LibraryService.Changed += OnChanged;
                SessionHub.Changed += OnChanged; // "offen"
            },
            () =>
            {
                LibraryService.Changed -= OnChanged;
                SessionHub.Changed -= OnChanged;
            },
            Refresh);
    }

    public ListBox List => _layout.List;

    public TextBox SearchBox => _layout.Toolbar.SearchBox;

    public ViewSwitch View => _view;

    public ComboBox ProtocolChoice => _protocol;

    public InfoBar Message => _layout.Message;

    public Button ConnectButton => _connect;

    public void ShowMessage(string text, InfoSeverity severity) => _layout.Message.Show(text, severity);

    /// <summary>Filters the list to one folder ("Verbindungen zeigen" of the folder page).</summary>
    public void ShowFolder(Guid folderId)
    {
        RefreshFolders();
        _folder.SelectedIndex = Math.Max(0, _folders.ToList().FindIndex(folder => folder.Id == folderId) + 1);
        _page = 0;
        Refresh();
    }

    /// <summary>Every connection again ("Alle Verbindungen" of the menu): no folder in the filter.</summary>
    public void ShowAll()
    {
        if (_folder.SelectedIndex > 0)
        {
            _folder.SelectedIndex = 0;
            _page = 0;
            Refresh();
        }
    }

    /// <summary>The folder chosen in the toolbar (a new connection goes there).</summary>
    private Guid? FolderFilter => _folder.SelectedIndex > 0 && _folder.SelectedIndex <= _folders.Count ? _folders[_folder.SelectedIndex - 1].Id : null;

    public void Refresh()
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        _layout.ShowPolicy(locked ? ListLayout<RemoteConnection>.LockedNote(T("Verbindungen", "connections")) : null);
        RefreshFolders();

        var query = new ConnectionQuery
        {
            Search = _layout.Toolbar.SearchText,
            Protocol = _protocol.SelectedIndex > 0 ? (ConnectionProtocol)(_protocol.SelectedIndex - 1) : null,
            FolderId = FolderFilter,
            FavoritesOnly = _favorites.IsChecked == true,
            Sort = Sorts[Math.Max(0, _sort.SelectedIndex)],
            Descending = _descending.IsChecked == true,
            Page = _page + 1,
            PageSize = PageSize,
        };
        var result = LibraryService.Query(query);
        _page = result.Page - 1;
        var all = LibraryService.Connections().Count;
        var count = result.Total == all ? (all == 1 ? T("1 Verbindung", "1 connection") : F("{0} Verbindungen", "{0} connections", all)) : F("{0} von {1} Verbindungen", "{0} of {1} connections", result.Total, all);
        var empty = all == 0
            ? new EmptyState("monitor", T("Noch keine Verbindung", "No connection yet"), T("Lege deine erste Verbindung an – oder importiere eine RDP-Datei bzw. eine Bibliothek von MatGate.", "Create your first connection – or import an RDP file or a MatGate library."),
                locked ? null : NewButton())
            : new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Keine Verbindung passt zu Suche und Filter.", "No connection matches the search and filter."));
        _layout.Show(result.Items, connection => connection.Id, count, empty, _page, result.PageCount, result.Total, PageSize);
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("Neue Verbindung", "New connection"), "MatButton.Primary");
        button.Click += (_, _) => Ui.MainOf(this)?.ShowConnectionForm(null, FolderFilter);
        return button;
    }

    private void RefreshFolders()
    {
        var chosen = FolderFilter;
        _folders = [.. LibraryService.Folders().OrderBy(folder => LibraryService.FolderPath(folder.Id), StringComparer.CurrentCultureIgnoreCase)];
        var names = new List<string> { T("Alle Ordner", "All folders") };
        names.AddRange(_folders.Select(folder => LibraryService.FolderPath(folder.Id)));
        if (_folder.ItemsSource is IReadOnlyList<string> current && current.SequenceEqual(names))
        {
            return;
        }

        _folder.ItemsSource = names;
        var index = chosen is { } id ? _folders.ToList().FindIndex(folder => folder.Id == id) + 1 : 0;
        _folder.SelectedIndex = Math.Max(0, index);
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void ApplyButtons()
    {
        var connection = _layout.SelectedItem;
        var locked = AccessPolicy.IsConfigurationLocked;
        _connect.IsEnabled = connection is not null;
        _new.IsEnabled = _import.IsEnabled = !locked;
        _edit.IsEnabled = connection is not null;
        _duplicate.IsEnabled = _delete.IsEnabled = connection is not null && !locked;
    }

    private void Edit()
    {
        if (_layout.SelectedItem is { } connection)
        {
            Ui.MainOf(this)?.ShowConnectionForm(connection.Id);
        }
    }

    private async Task DuplicateAsync()
    {
        if (_layout.SelectedItem is not { } connection)
        {
            return;
        }

        try
        {
            await SshKeys.UnlockAsync(connection.Id);
            var copy = LibraryService.DuplicateConnection(connection.Id);
            Ui.MainOf(this)?.ShowConnectionForm(copy.Id);
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>Opens the session of a connection (RDP/VNC: a session window; SSH: the terminal).</summary>
    private async Task ConnectAsync(RemoteConnection connection)
    {
        try
        {
            await SessionLauncher.OpenAsync(connection, Ui.WindowOf(this));
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task ImportAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Verbindungen importieren", "Import connections"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(T("MatGate und Remote Desktop", "MatGate and Remote Desktop")) { Patterns = ["*.thixgate.json", "*.rdp"] },
                new FilePickerFileType(T("Alle Dateien", "All files")) { Patterns = ["*"] },
            ],
        });
        var results = new List<string>();
        foreach (var file in files)
        {
            if (file.TryGetLocalPath() is not { } path)
            {
                continue;
            }

            try
            {
                results.Add(TransferService.Import(path).Summary);
            }
            catch (BusinessException exception)
            {
                _layout.Message.Show($"{Path.GetFileName(path)}: {exception.Message}", InfoSeverity.Error);
                return;
            }
        }

        if (results.Count > 0)
        {
            _layout.Message.Show(string.Join(" ", results), InfoSeverity.Success);
        }
    }

    private async Task ExportAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("Bibliothek exportieren", "Export library"),
            SuggestedFileName = T("Verbindungen", "Connections") + TransferService.FileExtension,
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType(T("MatGate-Bibliothek", "MatGate library")) { Patterns = ["*.thixgate.json"] }],
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            TransferService.Export(path);
            _layout.Message.Show(F("Die Bibliothek ist in {0} gespeichert – ohne Passwörter.", "The library is saved in {0} – without passwords.", Path.GetFileName(path)), InfoSeverity.Success);
        }
        catch (IOException exception)
        {
            _layout.Message.Show(F("Die Datei konnte nicht geschrieben werden: {0}", "The file could not be written: {0}", exception.Message), InfoSeverity.Error);
        }
    }

    private Control Item(RemoteConnection connection)
    {
        var tiles = _view.AsTiles;
        var connect = tiles
            ? new Button { Padding = new Thickness(6), Content = new MatIcon { Icon = "play", Size = 16 } }.Themed("MatButton.Ghost")
            : Ui.Button("play", T("Verbinden", "Connect"));
        AutomationProperties.SetName(connect, F("{0} verbinden", "Connect {0}", connection.Name));
        if (tiles)
        {
            ToolTip.SetTip(connect, T("Verbinden", "Connect"));
        }

        connect.VerticalAlignment = VerticalAlignment.Center;
        connect.Margin = new Thickness(tiles ? 0 : 8, 0, 0, 0);
        connect.Click += async (_, e) =>
        {
            e.Handled = true;
            await ConnectAsync(connection);
        };
        return tiles ? ConnectionCards.Tile(connection, ShowError, connect) : ConnectionCards.Row(connection, ShowError, connect);
    }

    private void ShowError(string text) => _layout.Message.Show(text, InfoSeverity.Error);
}
