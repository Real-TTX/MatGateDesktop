using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Matgate.Files;
using Matgate.Models;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;

namespace MatGate.Sessions;

/// <summary>
/// The file manager of a file connection (SFTP, FTP, SMB, WebDAV) in a tab - what Matgate's file manager does, with its code
/// (<see cref="FileSession"/>): navigate (path field, Hoch, Aktualisieren), Neu (Ordner, Datei), Hochladen (Dateien, a whole folder, an
/// archive unpacked on the way; or drop files and folders from Explorer / Finder), Herunterladen (files, folders, as ZIP), Öffnen with the
/// program of this computer, Umbenennen, Löschen, ZIP erstellen, Entpacken, Kopieren / Ausschneiden / Einfügen also between two file tabs,
/// Kopieren nach … another open file tab. Several rows can be chosen; keys as in Explorer (Entf, F2, Strg+C/X/V, Rücktaste, F5).
/// </summary>
public sealed class FilesView : UserControl, ISessionPanel
{
    private static readonly List<FilesView> Open = [];
    private static (FilesView Source, IReadOnlyList<string> Paths, bool Cut)? _clipboard;

    private readonly RemoteConnection _connection;
    private readonly TextBox _path = new() { MinWidth = 240 };
    private readonly DataTable<FileGatewayEntry> _table = new(T("Dateien", "Files"));
    private readonly InfoBar _message = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _up = Ui.Button("arrow-up", T("Hoch", "Up"));
    private readonly Button _refresh = Ui.Button("refresh", T("Aktualisieren", "Refresh"));
    private readonly Button _new = Ui.Button("plus", T("Neu", "New"));
    private readonly Button _upload = Ui.Button("upload", T("Hochladen", "Upload"));
    private readonly Button _download = Ui.Button("download", T("Herunterladen", "Download"));
    private readonly Button _more = Ui.Button("more-horizontal", T("Aktionen", "Actions"));
    private CancellationTokenSource _work = new();
    private FileSession? _session;
    private string _folder = "/";
    private bool _busy;

    public FilesView(RemoteConnection connection)
    {
        _connection = connection;
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_path, T("Pfad", "Path"));
        _path.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await NavigateAsync(_path.Text ?? "/");
            }
        };
        _up.Click += async (_, _) => await NavigateAsync(RemoteFiles.ParentVirtualPath(_folder));
        _refresh.Click += async (_, _) => await NavigateAsync(_folder);
        _new.Flyout = Menu((T("Ordner …", "Folder …"), "folder", () => NewAsync(folder: true)), (T("Datei …", "File …"), "file", () => NewAsync(folder: false)));
        _upload.Flyout = Menu((T("Dateien …", "Files …"), "file", UploadFilesAsync), (T("Ordner …", "Folder …"), "folder", UploadFolderAsync), (T("Archiv hochladen und entpacken …", "Upload and extract archive …"), "archive", UploadArchiveAsync));
        _download.Click += async (_, _) => await DownloadAsync();
        _more.Flyout = new MenuFlyout();
        ((MenuFlyout)_more.Flyout).Opening += (_, _) => ((MenuFlyout)_more.Flyout).ItemsSource = ActionItems();

        _table.List.SelectionMode = SelectionMode.Multiple;
        _table.EmptyText = T("Dieser Ordner ist leer.", "This folder is empty.");
        _table.AddColumn(T("Name", "Name"), "3*", entry => NameCell(entry))
            .AddColumn(T("Größe", "Size"), "110", entry => DataTable<FileGatewayEntry>.TextCell(entry.IsDirectory ? "" : Size(entry.Size), "Mat.TextMuted"), alignRight: true)
            .AddColumn(T("Geändert", "Modified"), "160", entry => DataTable<FileGatewayEntry>.TextCell(entry.ModifiedAt is { } at ? at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "", "Mat.TextMuted"));
        _table.ItemActivated += async (_, entry) => await OpenAsync(entry);
        _table.SelectionChanged += (_, _) => ShowStatus();
        _table.List.ContextRequested += (_, e) =>
        {
            var menu = new ContextMenu { ItemsSource = ActionItems() };
            menu.Open(_table.List);
            e.Handled = true;
        };
        AddHandler(KeyDownEvent, async (_, e) => await KeyAsync(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(_table, true);
        _table.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && _session is not null ? DragDropEffects.Copy : DragDropEffects.None);
        _table.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles() is { } items)
            {
                await UploadLocalAsync([.. items.Select(item => item.TryGetLocalPath()).OfType<string>()]);
            }
        });

        var tools = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        tools.Children.AddRange([_up, _refresh, new Border { Width = 4 }, _new, _upload, _download, _more]);
        var head = new DockPanel { Margin = new Thickness(16, 12, 16, 8) };
        head.Children.Add(Ui.Docked(tools, Dock.Right));
        head.Children.Add(new Border { Margin = new Thickness(0, 0, 12, 0), Child = _path });
        _status.Themed("MatText.Muted");
        var foot = new Border { Padding = new Thickness(16, 6), Child = _status };
        var root = new DockPanel();
        root.Children.Add(Ui.Docked(head, Dock.Top));
        root.Children.Add(Ui.Docked(new Border { Margin = new Thickness(16, 0, 16, 8), Child = _message }, Dock.Top));
        root.Children.Add(Ui.Docked(foot, Dock.Bottom));
        root.Children.Add(new Border { Margin = new Thickness(16, 0), Child = _table });
        Content = root;
        IsEnabled = false;
    }

    public Control View => this;

    /// <summary>The folder shown (tests).</summary>
    public string Folder => _folder;

    /// <summary>The rows shown (tests).</summary>
    public IReadOnlyList<FileGatewayEntry> Entries => _table.List.ItemsSource as IReadOnlyList<FileGatewayEntry> ?? [];

    /// <summary>The session (tests).</summary>
    internal FileSession? Session => _session;

    public DataTable<FileGatewayEntry> Table => _table;

    // ================================================================= life cycle

    public async Task ConnectAsync(AskSignIn ask, CancellationToken cancellationToken)
    {
        var session = await FileSession.OpenAsync(_connection, ask, cancellationToken);
        var listing = await session.ListAsync("/", cancellationToken);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            _session = session;
            _work = new CancellationTokenSource();
            lock (Open)
            {
                Open.Add(this);
            }

            IsEnabled = true;
            Show(listing);
        });
    }

    public void Disconnect()
    {
        _work.Cancel();
        _session = null;
        IsEnabled = false;
        lock (Open)
        {
            Open.Remove(this);
        }

        if (_clipboard?.Source == this)
        {
            _clipboard = null;
        }
    }

    public void FocusPanel() => _table.List.Focus();

    // ================================================================= showing

    /// <summary>Shows a folder ("/" the top).</summary>
    public async Task NavigateAsync(string folder)
    {
        await RunAsync(null, async (session, token) => Show(await session.ListAsync(RemoteFiles.NormalizeVirtualPath(folder), token)), refresh: false);
    }

    private void Show(FileGatewayListResult listing)
    {
        _folder = listing.Path;
        _path.Text = listing.Path;
        _up.IsEnabled = listing.Path != "/";
        _table.SetItems(listing.Entries, entry => entry.Path, selectFirst: false);
        ShowStatus();
    }

    private void ShowStatus()
    {
        if (_busy)
        {
            return;
        }

        var entries = Entries;
        var chosen = Selected();
        var folders = entries.Count(entry => entry.IsDirectory);
        _status.Text = chosen.Count > 0
            ? F("{0} ausgewählt · {1}", "{0} selected · {1}", chosen.Count, Size(chosen.Where(entry => !entry.IsDirectory).Sum(entry => entry.Size ?? 0)))
            : F("{0} Ordner, {1} Dateien", "{0} " + (folders == 1 ? "folder" : "folders") + ", {1} " + (entries.Count - folders == 1 ? "file" : "files"), folders, entries.Count - folders);
    }

    private Control NameCell(FileGatewayEntry entry)
    {
        var icon = entry.IsDirectory ? "folder" : FileOperations.IsArchive(entry.Name) ? "archive" : "file";
        var label = new IconLabel { Icon = icon, Text = entry.Name };
        ToolTip.SetTip(label, entry.Path);
        return label;
    }

    private IReadOnlyList<FileGatewayEntry> Selected() => [.. _table.List.SelectedItems?.OfType<FileGatewayEntry>() ?? []];

    // ================================================================= actions

    private IEnumerable<Control> ActionItems()
    {
        var chosen = Selected();
        var one = chosen.Count == 1 ? chosen[0] : null;
        var items = new List<Control>();
        void Add(string header, string icon, Func<Task> action, bool enabled = true, string? gesture = null)
        {
            var item = new MenuItem { Header = header, Icon = new IconLabel { Icon = icon }, IsEnabled = enabled && _session is not null };
            if (gesture is not null)
            {
                item.InputGesture = KeyGesture.Parse(gesture);
            }

            item.Click += async (_, _) => await action();
            items.Add(item);
        }

        var command = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
        Add(T("Öffnen", "Open"), "external", () => one is null ? Task.CompletedTask : OpenAsync(one), one is not null);
        Add(T("Herunterladen …", "Download …"), "download", DownloadAsync, chosen.Count > 0);
        Add(T("Als ZIP herunterladen …", "Download as ZIP …"), "archive", DownloadZipAsync, chosen.Count > 0);
        items.Add(new Separator());
        Add(T("Kopieren", "Copy"), "copy", () => ClipAsync(cut: false), chosen.Count > 0, $"{command}+C");
        Add(T("Ausschneiden", "Cut"), "paste", () => ClipAsync(cut: true), chosen.Count > 0, $"{command}+X");
        Add(T("Einfügen", "Paste"), "clipboard", PasteAsync, _clipboard is not null, $"{command}+V");
        var others = OtherTabs();
        if (others.Count > 0 && chosen.Count > 0)
        {
            var copyTo = new MenuItem { Header = T("Kopieren nach", "Copy to"), Icon = new IconLabel { Icon = "copy" } };
            copyTo.ItemsSource = others.Select(other =>
            {
                var target = new MenuItem { Header = $"{other._connection.Name} › {other._folder}" };
                target.Click += async (_, _) => await CopyToAsync(other, move: false);
                return target;
            }).ToList();
            items.Add(copyTo);
        }

        items.Add(new Separator());
        Add(T("Umbenennen …", "Rename …"), "edit", () => one is null ? Task.CompletedTask : RenameAsync(one), one is not null, "F2");
        Add(T("ZIP erstellen …", "Create ZIP …"), "archive", ZipIntoAsync, chosen.Count > 0);
        Add(T("Hier entpacken", "Extract here"), "archive", () => one is null ? Task.CompletedTask : ExtractAsync(one), one is { IsDirectory: false } && FileOperations.IsArchive(one.Name));
        items.Add(new Separator());
        Add(T("Löschen …", "Delete …"), "trash", DeleteAsync, chosen.Count > 0, "Delete");
        return items;
    }

    private static MenuFlyout Menu(params (string Header, string Icon, Func<Task> Action)[] entries)
    {
        var flyout = new MenuFlyout();
        flyout.ItemsSource = entries.Select(entry =>
        {
            var item = new MenuItem { Header = entry.Header, Icon = new IconLabel { Icon = entry.Icon } };
            item.Click += async (_, _) => await entry.Action();
            return item;
        }).ToList();
        return flyout;
    }

    private async Task KeyAsync(KeyEventArgs e)
    {
        if (_session is null || e.Source is TextBox)
        {
            return;
        }

        var command = e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        Func<Task>? action = e.Key switch
        {
            Key.Delete => DeleteAsync,
            Key.F2 when Selected() is [var one] => () => RenameAsync(one),
            Key.F5 => () => NavigateAsync(_folder),
            Key.Back => () => NavigateAsync(RemoteFiles.ParentVirtualPath(_folder)),
            Key.C when command => () => ClipAsync(cut: false),
            Key.X when command => () => ClipAsync(cut: true),
            Key.V when command => PasteAsync,
            Key.A when command => () =>
            {
                _table.List.SelectAll();
                return Task.CompletedTask;
            },
            _ => null,
        };
        if (action is not null)
        {
            e.Handled = true;
            await action();
        }
    }

    private async Task OpenAsync(FileGatewayEntry entry)
    {
        if (entry.IsDirectory)
        {
            await NavigateAsync(entry.Path);
            return;
        }

        // A file opens with the program of this computer (Matgate's preview in the browser): a copy in the temporary folder.
        await RunAsync(F("„{0}“ wird geöffnet …", "Opening “{0}” …", entry.Name), async (session, token) => Ui.OpenExternal(await session.DownloadTemporaryAsync(entry.Path, token)), refresh: false);
    }

    private async Task NewAsync(bool folder)
    {
        var name = await PromptDialog.AskAsync(Ui.WindowOf(this), folder ? T("Neuer Ordner", "New folder") : T("Neue Datei", "New file"), T("Name", "Name"), folder ? T("Neuer Ordner", "New folder") : T("Neue Datei.txt", "New file.txt"), T("Anlegen", "Create"));
        if (name is null)
        {
            return;
        }

        await RunAsync(null, (session, token) => folder ? session.CreateFolderAsync(_folder, name, token) : session.CreateFileAsync(_folder, name, token));
    }

    private async Task UploadFilesAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Dateien hochladen", "Upload files"), AllowMultiple = true });
        await UploadLocalAsync([.. files.Select(file => file.TryGetLocalPath()).OfType<string>()]);
    }

    private async Task UploadFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Ordner hochladen", "Upload folders"), AllowMultiple = true });
        await UploadLocalAsync([.. folders.Select(folder => folder.TryGetLocalPath()).OfType<string>()]);
    }

    private async Task UploadArchiveAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Archiv hochladen und entpacken", "Upload and extract archive"),
            FileTypeFilter = [new FilePickerFileType(T("Archive", "Archives")) { Patterns = ["*.zip", "*.rar", "*.7z", "*.tar", "*.gz", "*.tgz", "*.bz2", "*.xz"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } archive)
        {
            await RunAsync(F("„{0}“ wird entpackt …", "Extracting “{0}” …", Path.GetFileName(archive)), async (session, token) =>
            {
                var count = await session.UploadAndExtractAsync(_folder, archive, token);
                Ui.Post(() => _message.Show(F("{0} Dateien entpackt.", count == 1 ? "{0} file extracted." : "{0} files extracted.", count), InfoSeverity.Success));
            });
        }
    }

    /// <summary>Uploads local files and folders into the folder shown (the file picker, a drop from Explorer / Finder).</summary>
    public async Task UploadLocalAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        await RunAsync(T("Hochladen …", "Uploading …"), async (session, token) =>
        {
            var index = 0;
            foreach (var path in paths)
            {
                index++;
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                if (Directory.Exists(path))
                {
                    Progress(F("Ordner „{0}“ ({1}/{2}) …", "Folder “{0}” ({1}/{2}) …", name, index, paths.Count));
                    await session.UploadFolderAsync(_folder, path, token);
                }
                else
                {
                    var length = new FileInfo(path).Length;
                    await session.UploadAsync(_folder, path, new Progress<long>(done => Progress(F("„{0}“ ({1}/{2}): {3} von {4}", "“{0}” ({1}/{2}): {3} of {4}", name, index, paths.Count, Size(done), Size(length)))), token);
                }
            }

            Ui.Post(() => _message.Show(paths.Count == 1 ? F("„{0}“ wurde hochgeladen.", "“{0}” was uploaded.", Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0]))) : F("{0} Einträge wurden hochgeladen.", "{0} items were uploaded.", paths.Count), InfoSeverity.Success));
        });
    }

    private async Task DownloadAsync()
    {
        var chosen = Selected();
        if (chosen.Count == 0 || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        if (chosen is [{ IsDirectory: false } file])
        {
            var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = T("Herunterladen", "Download"), SuggestedFileName = file.Name });
            if (target?.TryGetLocalPath() is { } local)
            {
                await RunAsync(F("„{0}“ wird heruntergeladen …", "Downloading “{0}” …", file.Name), async (session, token) =>
                {
                    await session.DownloadAsync(file.Path, local, new Progress<long>(done => Progress(F("„{0}“: {1} von {2}", "“{0}”: {1} of {2}", file.Name, Size(done), Size(file.Size ?? 0)))), token);
                    Ui.Post(() => _message.Show(F("„{0}“ liegt in {1}.", "“{0}” is in {1}.", file.Name, Path.GetDirectoryName(local)), InfoSeverity.Success));
                }, refresh: false);
            }

            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Herunterladen in", "Download to") });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } into)
        {
            return;
        }

        await RunAsync(T("Herunterladen …", "Downloading …"), async (session, token) =>
        {
            foreach (var entry in chosen)
            {
                Progress(F("„{0}“ …", "“{0}” …", entry.Name));
                var local = Path.Combine(into, RemoteFiles.SafeFileName(entry.Name));
                if (entry.IsDirectory)
                {
                    await session.DownloadFolderAsync(entry.Path, local, token);
                }
                else
                {
                    await session.DownloadAsync(entry.Path, local, null, token);
                }
            }

            Ui.Post(() => _message.Show(F("{0} Einträge liegen in {1}.", chosen.Count == 1 ? "{0} item is in {1}." : "{0} items are in {1}.", chosen.Count, into), InfoSeverity.Success));
        }, refresh: false);
    }

    private async Task DownloadZipAsync()
    {
        var chosen = Selected();
        if (chosen.Count == 0 || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var suggested = (chosen.Count == 1 ? Path.GetFileNameWithoutExtension(chosen[0].Name) : RemoteFiles.FileNameFromPath(_folder) is { Length: > 0 } name ? name : T("Dateien", "Files")) + ".zip";
        var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = T("Als ZIP herunterladen", "Download as ZIP"), SuggestedFileName = suggested, DefaultExtension = "zip" });
        if (target?.TryGetLocalPath() is { } local)
        {
            await RunAsync(T("ZIP wird erstellt …", "Creating ZIP …"), async (session, token) =>
            {
                await session.DownloadZipAsync([.. chosen.Select(entry => entry.Path)], local, token);
                Ui.Post(() => _message.Show(F("{0} liegt in {1}.", "{0} is in {1}.", Path.GetFileName(local), Path.GetDirectoryName(local)), InfoSeverity.Success));
            }, refresh: false);
        }
    }

    private async Task RenameAsync(FileGatewayEntry entry)
    {
        var name = await PromptDialog.AskAsync(Ui.WindowOf(this), T("Umbenennen", "Rename"), T("Neuer Name", "New name"), entry.Name, T("Umbenennen", "Rename"));
        if (name is not null && name != entry.Name)
        {
            await RunAsync(F("„{0}“ wird umbenannt …", "Renaming “{0}” …", entry.Name), (session, token) => session.RenameAsync(entry.Path, name, token));
        }
    }

    private async Task DeleteAsync()
    {
        var chosen = Selected();
        if (chosen.Count == 0)
        {
            return;
        }

        var what = chosen.Count == 1 ? F("„{0}“", "“{0}”", chosen[0].Name) + (chosen[0].IsDirectory ? T(" mit allem darin", " with everything in it") : "") : F("{0} Einträge", "{0} items", chosen.Count);
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Löschen?", "Delete?"), F("{0} wird auf dem Server gelöscht. Das lässt sich nicht rückgängig machen.", "{0} will be deleted on the server. This cannot be undone.", what), T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        await RunAsync(T("Löschen …", "Deleting …"), (session, token) => session.DeleteAsync([.. chosen.Select(entry => entry.Path)], token));
    }

    private async Task ZipIntoAsync()
    {
        var chosen = Selected();
        var suggested = chosen.Count == 1 ? Path.GetFileNameWithoutExtension(chosen[0].Name) + ".zip" : T("Archiv.zip", "Archive.zip");
        var name = await PromptDialog.AskAsync(Ui.WindowOf(this), T("ZIP erstellen", "Create ZIP"), T("Name des Archivs", "Archive name"), suggested, T("Erstellen", "Create"));
        if (name is not null)
        {
            await RunAsync(T("ZIP wird erstellt …", "Creating ZIP …"), async (session, token) =>
            {
                var created = await session.ZipIntoAsync([.. chosen.Select(entry => entry.Path)], _folder, name, token);
                Ui.Post(() => _message.Show(F("„{0}“ wurde erstellt.", "“{0}” was created.", created), InfoSeverity.Success));
            });
        }
    }

    private async Task ExtractAsync(FileGatewayEntry archive) =>
        await RunAsync(F("„{0}“ wird entpackt …", "Extracting “{0}” …", archive.Name), async (session, token) =>
        {
            var count = await session.ExtractAsync(archive.Path, _folder, token);
            Ui.Post(() => _message.Show(F("{0} Dateien entpackt.", count == 1 ? "{0} file extracted." : "{0} files extracted.", count), InfoSeverity.Success));
        });

    // ---- clipboard between file tabs ----

    private Task ClipAsync(bool cut)
    {
        var chosen = Selected();
        if (chosen.Count > 0)
        {
            _clipboard = (this, [.. chosen.Select(entry => entry.Path)], cut);
            _message.Show(cut
                ? F("{0} Einträge ausgeschnitten – in einem Ordner (auch eines anderen Datei-Tabs) einfügen.", chosen.Count == 1 ? "{0} item cut – paste it into a folder (also of another file tab)." : "{0} items cut – paste them into a folder (also of another file tab).", chosen.Count)
                : F("{0} Einträge kopiert – in einem Ordner (auch eines anderen Datei-Tabs) einfügen.", chosen.Count == 1 ? "{0} item copied – paste it into a folder (also of another file tab)." : "{0} items copied – paste them into a folder (also of another file tab).", chosen.Count), InfoSeverity.Info);
        }

        return Task.CompletedTask;
    }

    private async Task PasteAsync()
    {
        if (_clipboard is not { } clip || clip.Source._session is null)
        {
            return;
        }

        await clip.Source.CopyToAsync(this, clip.Cut, clip.Paths);
        if (clip.Cut)
        {
            _clipboard = null;
        }
    }

    private Task CopyToAsync(FilesView target, bool move) => CopyToAsync(target, move, [.. Selected().Select(entry => entry.Path)]);

    private async Task CopyToAsync(FilesView target, bool move, IReadOnlyList<string> paths)
    {
        if (_session is not { } source || target._session is not { } into)
        {
            return;
        }

        await target.RunAsync(move ? T("Verschieben …", "Moving …") : T("Kopieren …", "Copying …"), async (_, token) =>
        {
            var result = await source.CopyToAsync(paths, into, target._folder, move, token);
            Ui.Post(() => target._message.Show(result.Failed.Count == 0
                ? (move ? F("{0} Dateien verschoben.", "{0} files moved.", result.Copied) : F("{0} Dateien kopiert.", "{0} files copied.", result.Copied))
                : (move ? F("{0} Dateien verschoben, nicht geklappt: {1}", "{0} files moved, failed: {1}", result.Copied, string.Join("; ", result.Failed)) : F("{0} Dateien kopiert, nicht geklappt: {1}", "{0} files copied, failed: {1}", result.Copied, string.Join("; ", result.Failed))),
                result.Failed.Count == 0 ? InfoSeverity.Success : InfoSeverity.Warning));
        });
        if (move && target != this)
        {
            await NavigateAsync(_folder);
        }
    }

    private List<FilesView> OtherTabs()
    {
        lock (Open)
        {
            return [.. Open.Where(view => view != this && view._session is not null)];
        }
    }

    // ---- running ----

    /// <summary>Runs an operation with a status line; errors go into the message bar; the folder is read again afterwards.</summary>
    private async Task RunAsync(string? status, Func<FileSession, CancellationToken, Task> action, bool refresh = true)
    {
        if (_session is not { } session)
        {
            return;
        }

        if (status is not null)
        {
            _busy = true;
            _status.Text = status;
            _message.Hide();
        }

        try
        {
            await Task.Run(() => action(session, _work.Token));
            if (refresh)
            {
                Show(await session.ListAsync(_folder, _work.Token));
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _busy = false;
            ShowStatus();
        }
    }

    private void Progress(string text) => Ui.Post(() =>
    {
        if (_busy)
        {
            _status.Text = text;
        }
    });

    public static string Size(long? bytes)
    {
        if (bytes is not { } value)
        {
            return "";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)value;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value} B" : $"{size.ToString(size < 10 ? "0.0" : "0", CultureInfo.CurrentCulture)} {units[unit]}";
    }
}
