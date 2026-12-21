using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Dialogs;

namespace MatGate.Pages;

/// <summary>
/// "Ordner": the folders of the library with their path and how many connections they hold. Toolbar: search, sort. Below: Neuer Ordner,
/// Bearbeiten, Verbindungen zeigen … Löschen (connections move to the folder above).
/// </summary>
public sealed class FoldersPage : UserControl
{
    private readonly ListLayout<RemoteFolder> _layout;
    private readonly ComboBox _sort;
    private readonly Button _new = Ui.Button("plus", T("Neuer Ordner", "New folder"), "MatButton.Primary");
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _show = Ui.Button("list", T("Verbindungen zeigen", "Show connections"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    public FoldersPage()
    {
        _layout = new ListLayout<RemoteFolder>(T("Ordner", "Folders"),
            T("Ordner ordnen die Bibliothek – zum Beispiel nach Kunde, Standort oder Umgebung. Ordner lassen sich ineinander legen.", "Folders organize the library – for example by customer, location or environment. Folders can be nested."),
            T("Ordner suchen", "Search folders"), T("Ordner", "Folders"), Row);
        _sort = _layout.Toolbar.AddChoice(T("Sortierung", "Sort"), [T("Nach Pfad", "By path"), T("Nach Anzahl Verbindungen", "By number of connections"), T("Zuletzt geändert", "Last changed")], 220);
        _layout.Toolbar.Changed += (_, _) => Refresh();
        _layout.Actions.Children.AddRange([_new, _edit, _show, _delete]);
        ActionBar.SetSeparated(_delete, true);
        _layout.SelectionChanged += (_, _) => ApplyButtons();
        _layout.ItemActivated += (_, folder) => Ui.MainOf(this)?.ShowFolderForm(folder.Id);
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowFolderForm(null);
        _edit.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } folder)
            {
                Ui.MainOf(this)?.ShowFolderForm(folder.Id);
            }
        };
        _show.Click += (_, _) =>
        {
            if (_layout.SelectedItem is { } folder)
            {
                Ui.MainOf(this)?.ShowConnections(folder.Id);
            }
        };
        _delete.Click += async (_, _) =>
        {
            if (_layout.SelectedItem is { } folder)
            {
                await FolderForm.DeleteAsync(this, folder, _layout.Message.Show);
            }
        };
        Content = _layout;
        Ui.WhileShown(this, () => LibraryService.Changed += OnChanged, () => LibraryService.Changed -= OnChanged, Refresh);
    }

    public ListBox List => _layout.List;

    public void ShowMessage(string text, InfoSeverity severity) => _layout.Message.Show(text, severity);

    public void Refresh()
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        _layout.ShowPolicy(locked ? ListLayout<RemoteFolder>.LockedNote(T("Ordner", "folders")) : null);
        var search = _layout.Toolbar.SearchText;
        var all = LibraryService.Folders();
        IEnumerable<RemoteFolder> folders = all.Where(folder => search.Length == 0 || LibraryService.FolderPath(folder.Id).Contains(search, StringComparison.CurrentCultureIgnoreCase));
        folders = _sort.SelectedIndex switch
        {
            1 => folders.OrderByDescending(folder => LibraryService.CountIn(folder.Id)),
            2 => folders.OrderByDescending(folder => folder.UpdateDate),
            _ => folders.OrderBy(folder => LibraryService.FolderPath(folder.Id), StringComparer.CurrentCultureIgnoreCase),
        };
        var list = folders.ToList();
        var count = list.Count == all.Count ? (all.Count == 1 ? T("1 Ordner", "1 folder") : F("{0} Ordner", "{0} folders", all.Count)) : F("{0} von {1} Ordnern", "{0} of {1} folders", list.Count, all.Count);
        var empty = all.Count == 0
            ? new EmptyState("folder", T("Noch keine Ordner", "No folders yet"), T("Ordner halten die Bibliothek übersichtlich.", "Folders keep the library tidy."), locked ? null : NewButton())
            : new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Kein Ordner passt zur Suche.", "No folder matches the search."));
        _layout.Show(list, folder => folder.Id, count, empty);
        ApplyButtons();
    }

    private Button NewButton()
    {
        var button = Ui.Button("plus", T("Neuer Ordner", "New folder"), "MatButton.Primary");
        button.Click += (_, _) => Ui.MainOf(this)?.ShowFolderForm(null);
        return button;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    private void ApplyButtons()
    {
        var folder = _layout.SelectedItem;
        var locked = AccessPolicy.IsConfigurationLocked;
        _new.IsEnabled = !locked;
        _edit.IsEnabled = _show.IsEnabled = folder is not null;
        _delete.IsEnabled = folder is not null && !locked;
    }

    private static Control Row(RemoteFolder folder)
    {
        var count = LibraryService.CountIn(folder.Id);
        var text = new StackPanel
        {
            Margin = new Thickness(16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = folder.Name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = LibraryService.FolderPath(folder.Id), TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
            },
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 52 };
        row.Children.Add(Ui.IconTile("folder", 44, 22));
        row.Children.Add(Ui.Cell(text, 0, 1));
        row.Children.Add(Ui.Cell(new Border { Child = new TextBlock { Text = count == 1 ? T("1 Verbindung", "1 connection") : F("{0} Verbindungen", "{0} connections", count) } }.Themed("MatBadge.Soft"), 0, 2));
        return row;
    }
}

/// <summary>Create / update a folder: name and the folder it lies in. Buttons: Speichern, Zurück … Löschen.</summary>
public sealed class FolderForm : UserControl
{
    private readonly EditLayout _layout = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _parent = new() { MinWidth = 320 };
    private IReadOnlyList<RemoteFolder> _parents = [];
    private RemoteFolder? _existing;

    public FolderForm()
    {
        AutomationProperties.SetName(_name, "Name");
        var general = _layout.AddTab(T("Allgemein", "General"));
        EditLayout.ColumnOf(general).Children.AddRange(
        [
            _layout.Fields.Add(nameof(RemoteFolder.Name), "Name", _name, tab: general),
            _layout.Fields.Add(nameof(RemoteFolder.ParentId), T("Liegt in", "Located in"), _parent, T("Oben: der Ordner liegt in keinem anderen.", "Top: the folder is not inside another one."), general),
        ]);
        _layout.Save.Click += (_, _) =>
        {
            RemoteFolder? saved = null;
            if (_layout.Run(() => saved = LibraryService.SaveFolder(Collect())))
            {
                Closed?.Invoke(F("Der Ordner „{0}“ wurde gespeichert.", "The folder “{0}” was saved.", saved!.Name));
            }
        };
        _layout.Back.Click += (_, _) => Closed?.Invoke(null);
        _layout.Delete.Click += async (_, _) =>
        {
            if (_existing is { } folder && await DeleteAsync(this, folder, _layout.Message.Show))
            {
                Closed?.Invoke(F("Der Ordner „{0}“ wurde gelöscht.", "The folder “{0}” was deleted.", folder.Name));
            }
        };
        Content = _layout;
    }

    public Action<string?>? Closed { get; set; }

    public EditLayout Layout => _layout;

    public TextBox NameBox => _name;

    /// <summary>A folder (null: a new one, inside <paramref name="parentId"/> when given).</summary>
    public void Load(Guid? folderId, Guid? parentId = null)
    {
        _layout.Reset();
        _existing = folderId is { } id ? LibraryService.FindFolder(id) : null;
        var all = LibraryService.Folders();
        var excluded = _existing is null ? [] : LibraryService.FolderAndChildren(all, _existing.Id);
        _parents = [.. all.Where(folder => !excluded.Contains(folder.Id)).OrderBy(folder => LibraryService.FolderPath(folder.Id), StringComparer.CurrentCultureIgnoreCase)];
        _parent.ItemsSource = new[] { T("Oben (kein Ordner)", "Top (no folder)") }.Concat(_parents.Select(folder => LibraryService.FolderPath(folder.Id))).ToList();
        _name.Text = _existing?.Name ?? "";
        _parent.SelectedIndex = (_existing is null ? parentId : _existing.ParentId) is { } parent ? _parents.ToList().FindIndex(folder => folder.Id == parent) + 1 : 0;
        _layout.SetHead("folder", _existing?.Name ?? T("Neuer Ordner", "New folder"),
            _existing is null ? T("Ein Ordner der Bibliothek", "A folder of the library") : F("{0} Verbindung(en) · {1}", LibraryService.CountIn(_existing.Id) == 1 ? "{0} connection · {1}" : "{0} connections · {1}", LibraryService.CountIn(_existing.Id), LibraryService.FolderPath(_existing.Id)));
        _layout.Delete.IsVisible = _existing is not null;
        _layout.Save.IsEnabled = _layout.Delete.IsEnabled = !AccessPolicy.IsConfigurationLocked;
    }

    public static async Task<bool> DeleteAsync(Control owner, RemoteFolder folder, Action<string, InfoSeverity> show)
    {
        var count = LibraryService.CountIn(folder.Id);
        var message = count == 0
            ? F("Der Ordner „{0}“ wird gelöscht.", "The folder “{0}” will be deleted.", folder.Name)
            : F("Der Ordner „{0}“ wird gelöscht. Seine {1} Verbindung(en) und Unterordner bleiben erhalten und rücken eine Ebene nach oben.",
                count == 1 ? "The folder “{0}” will be deleted. Its {1} connection and subfolders are kept and move up one level." : "The folder “{0}” will be deleted. Its {1} connections and subfolders are kept and move up one level.", folder.Name, count);
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), T("Ordner löschen?", "Delete folder?"), message, T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        try
        {
            LibraryService.DeleteFolder(folder.Id);
            show(F("Der Ordner „{0}“ wurde gelöscht.", "The folder “{0}” was deleted.", folder.Name), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    private RemoteFolder Collect() => (_existing ?? new RemoteFolder()) with
    {
        Name = _name.Text ?? "",
        ParentId = _parent.SelectedIndex > 0 && _parent.SelectedIndex <= _parents.Count ? _parents[_parent.SelectedIndex - 1].Id : null,
    };
}
