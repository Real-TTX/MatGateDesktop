using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using MatDesktop;
using MatGate.Core.Models;

namespace MatGate.Controls;

/// <summary>
/// THE list page of a CRUD entity (owner's UI rules): title and intro, the toolbar above the list (search, filter, sort), messages, the
/// list of card rows, below it the action bar (left-aligned, positive to negative, delete with a gap) - its buttons are also the menu of the right mouse button on a row - and the pager with the count.
/// Every list page of MatGate is one of these; several on one window work (no static state).
/// </summary>
public sealed class ListLayout<T> : UserControl where T : class
{
    private readonly ListBox _list = new();
    private readonly InfoBar _message = new();
    private readonly InfoBar _policy = new();
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Pager _pager = new(hideWhenSingle: true);
    private readonly ContentControl _empty = new() { Margin = new Thickness(0, 40, 0, 0) };

    private readonly ContentControl _headEnd = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis };

    public ListLayout(string title, string intro, string searchWatermark, string listName, Func<T, Control> row)
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        Toolbar = new ListToolbar(searchWatermark);
        _title.Text = title;
        _title.Themed("MatText.PageTitle");
        _count.Themed("MatText.Muted");

        _list.Themed("MatList");
        _list.ItemContainerTheme = Ui.Theme("MatCardRow");
        _list.ItemTemplate = new FuncDataTemplate<T>((item, _) => item is null ? new Panel() : row(item), supportsRecycling: false);
        AutomationProperties.SetName(_list, listName);

        var introText = new TextBlock
        {
            Text = intro,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 18),
        }.Themed("MatText.Muted");

        // Below the list: the pager with the count at the right, then the actions in a row of their own (left-aligned).
        _count.HorizontalAlignment = HorizontalAlignment.Right;
        var bottom = new StackPanel
        {
            Margin = new Thickness(0, 10, 0, 0),
            Spacing = 12,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Right, Children = { _pager, _count } }, Actions },
        };

        var page = new DockPanel { Margin = new Thickness(36, 28, 36, 24) };
        page.Children.Add(Ui.Docked(new DockPanel { Children = { Ui.Docked(_headEnd, Dock.Right), _title } }, Dock.Top));
        page.Children.Add(Ui.Docked(introText, Dock.Top));
        page.Children.Add(Ui.Docked(Toolbar, Dock.Top));
        page.Children.Add(Ui.Docked(new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { _policy, _message } }, Dock.Top));
        page.Children.Add(Ui.Docked(bottom, Dock.Bottom));
        page.Children.Add(new Panel { Children = { _list, _empty } });
        Content = page;

        _list.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        _list.DoubleTapped += (_, _) =>
        {
            if (_list.SelectedItem is T item)
            {
                ItemActivated?.Invoke(this, item);
            }
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && _list.SelectedItem is T item)
            {
                e.Handled = true;
                ItemActivated?.Invoke(this, item);
            }
        };
        _pager.PageChanged += (_, page) => PageChanged?.Invoke(this, page);
        Actions.ServeAsMenuOf(_list);
    }

    public event EventHandler? SelectionChanged;

    /// <summary>Double click or Enter on a row.</summary>
    public event EventHandler<T>? ItemActivated;

    /// <summary>The pager asks for another page (0-based).</summary>
    public event EventHandler<int>? PageChanged;

    public ListToolbar Toolbar { get; }

    /// <summary>The buttons below the list: positive to negative, <see cref="ActionBar.SetSeparated"/> for delete.</summary>
    public ActionBar Actions { get; } = new();

    public ListBox List => _list;

    public Pager Pager => _pager;

    public InfoBar Message => _message;

    public string CountText => _count.Text ?? "";

    public T? SelectedItem => _list.SelectedItem as T;

    /// <summary>Shows one page of items, keeps the selection where it can; the empty state when there are none.</summary>
    public void Show(IReadOnlyList<T> items, Func<T, Guid> idOf, string countText, Control emptyState, int pageIndex = 0, int pageCount = 1, int total = 0, int pageSize = 0)
    {
        var selected = SelectedItem is { } current ? idOf(current) : (Guid?)null;
        _list.ItemsSource = items;
        _list.SelectedItem = items.FirstOrDefault(item => idOf(item) == selected) ?? items.FirstOrDefault();
        _list.IsVisible = items.Count > 0;
        _empty.Content = emptyState;
        _empty.IsVisible = items.Count == 0;
        _count.Text = countText;
        _pager.Show(pageIndex, pageCount, total, pageSize);
    }

    /// <summary>The title of a page that shows more than one thing (the server it belongs to).</summary>
    public string Title
    {
        get => _title.Text ?? "";
        set => _title.Text = value;
    }

    /// <summary>The keys of a list: F2 is the button <paramref name="edit"/>, Del (on a Mac also the backspace key) the button <paramref name="delete"/>.</summary>
    public void UseKeys(Button edit, Button delete) => _list.KeyDown += (_, e) =>
    {
        var button = e.Key == Avalonia.Input.Key.F2 ? edit : Ui.IsDelete(e) ? delete : null;
        if (button is { IsVisible: true, IsEnabled: true })
        {
            e.Handled = true;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
    };

    /// <summary>What stands at the right of the title (the switch "Liste | Kacheln").</summary>
    public Control? HeadEnd
    {
        get => _headEnd.Content as Control;
        set => _headEnd.Content = value;
    }

    /// <summary>Compact lines below each other, or tiles side by side; <paramref name="item"/> builds one of them.</summary>
    public void ShowAs(bool tiles, Func<T, Control> item)
    {
        _list.ItemContainerTheme = new ControlTheme(typeof(ListBoxItem))
        {
            BasedOn = Ui.Theme("MatCardRow"),
            Setters =
            {
                new Setter(PaddingProperty, tiles ? new Thickness(14, 12) : new Thickness(10, 5)),
                new Setter(MarginProperty, tiles ? new Thickness(0, 0, 12, 12) : new Thickness(0, 0, 0, 4)),
            },
        };
        _list.ItemsPanel = new FuncTemplate<Panel?>(() => tiles ? new TilePanel() : new VirtualizingStackPanel());
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _list.ItemTemplate = new FuncDataTemplate<T>((each, _) => each is null ? new Panel() : item(each), supportsRecycling: false);
    }

    /// <summary>The note of a policy above the list (null hides it).</summary>
    public void ShowPolicy(string? text)
    {
        if (text is null)
        {
            _policy.Hide();
        }
        else
        {
            _policy.Show(text, InfoSeverity.Info);
        }
    }

    public static string LockedNote(string what) =>
        MatLanguage.F("Von deiner Organisation festgelegt: {0} lassen sich hier nicht anlegen oder ändern (Richtlinie LockConfiguration).", "Set by your organization: {0} cannot be created or changed here (LockConfiguration policy).", what);
}

/// <summary>
/// THE create/update page of an entity: head (icon tile, title, subtitle), messages, the areas as tabs, and the action bar
/// Speichern, (own actions), Zurück, gap, Löschen. <see cref="Run"/> shows a <see cref="BusinessException"/> at its field (choosing its
/// tab) or above the tabs.
/// </summary>
public sealed class EditLayout : UserControl
{
    private readonly ContentControl _tile = new() { Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new() { TextWrapping = TextWrapping.Wrap };

    public EditLayout()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _title.Themed("MatText.PageTitle");
        _subtitle.Themed("MatText.Muted");
        Save.IsDefault = true;
        ActionBar.SetSeparated(Delete, true);
        Message.Margin = new Thickness(0, 14, 0, 0);
        Tabs.Margin = new Thickness(0, 14, 0, 0);

        var head = new DockPanel
        {
            Children =
            {
                Ui.Docked(_tile, Dock.Left),
                new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _title, _subtitle } },
            },
        };
        var page = new DockPanel { Margin = new Thickness(36, 28, 36, 24) };
        page.Children.Add(Ui.Docked(head, Dock.Top));
        page.Children.Add(Ui.Docked(new ActionBar { Margin = new Thickness(0, 16, 0, 0), Children = { Save, Extra, Back, Delete } }, Dock.Bottom));
        page.Children.Add(Ui.Docked(Message, Dock.Top));
        page.Children.Add(Tabs);
        Content = page;
    }

    public Button Save { get; } = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");

    /// <summary>The page's own actions between Speichern and Zurück (e.g. "Verbinden", "Prüfen").</summary>
    public StackPanel Extra { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 8 };

    public Button Back { get; } = Ui.Button("back", T("Zurück", "Back"));

    public Button Delete { get; } = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");

    public InfoBar Message { get; } = new();

    public TabControl Tabs { get; } = new();

    public FormFields Fields { get; } = new();

    public string Title => _title.Text ?? "";

    /// <summary>Counts <see cref="Reset"/>: a save still under way tells by it that the page shows another item meanwhile.</summary>
    public int Opened { get; private set; }

    /// <summary>Head of the page.</summary>
    public void SetHead(string icon, string title, string subtitle)
    {
        var tile = Ui.IconTile(icon, 52, 26);
        tile.CornerRadius = new CornerRadius(14);
        SetHead(tile, title, subtitle);
    }

    /// <summary>Head of the page with a sign of its own (the kind of a connection).</summary>
    public void SetHead(Control sign, string title, string subtitle)
    {
        Sign = sign;
        _title.Text = title;
        _subtitle.Text = subtitle;
    }

    /// <summary>The sign in the head: a form changes it with the kind that is chosen.</summary>
    public Control? Sign
    {
        get => _tile.Content as Control;
        set => _tile.Content = value;
    }

    /// <summary>A tab with a scrolling column of fields.</summary>
    public TabItem AddTab(string header, params Control[] children)
    {
        var column = new PageColumn { MaxWidth = 760, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var child in children)
        {
            column.Children.Add(child);
        }

        var tab = new TabItem { Header = header, Content = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } };
        AutomationProperties.SetName(tab, header);
        Tabs.Items.Add(tab);
        return tab;
    }

    /// <summary>The column of fields of a tab (to add fields later).</summary>
    public static StackPanel ColumnOf(TabItem tab) => (StackPanel)((ScrollViewer)tab.Content!).Content!;

    /// <summary>Runs a save/delete of the business layer: true when it went through; otherwise the error is shown.</summary>
    public bool Run(Action action)
    {
        Message.Hide();
        Fields.Clear();
        try
        {
            action();
            return true;
        }
        catch (BusinessException exception)
        {
            if (!Fields.ShowError(exception.Field, exception.Message))
            {
                Message.Show(exception.Message, InfoSeverity.Error);
            }

            return false;
        }
    }

    /// <summary>
    /// <see cref="Run"/> for a save that goes over the network (Matgate): the buttons wait meanwhile; true when it went through. When the page shows
    /// another item by then, its buttons and fields are left alone; <paramref name="failed"/> hears of every error (without it, it stands above the tabs).
    /// </summary>
    public async Task<bool> RunAsync(Func<Task> action, Action<BusinessException>? failed = null)
    {
        var opened = Opened;
        Message.Hide();
        Fields.Clear();
        var buttons = new[] { Save, Delete, Back };
        var enabled = buttons.Select(button => button.IsEnabled).ToArray();
        foreach (var button in buttons)
        {
            button.IsEnabled = false;
        }

        try
        {
            await action();
            return true;
        }
        catch (BusinessException exception)
        {
            var isStillOpen = opened == Opened;
            if (isStillOpen ? !Fields.ShowError(exception.Field, exception.Message) : failed is null)
            {
                Message.Show(exception.Message, InfoSeverity.Error);
            }

            failed?.Invoke(exception);
            return false;
        }
        finally
        {
            for (var index = 0; index < buttons.Length && opened == Opened; index++)
            {
                buttons[index].IsEnabled = enabled[index];
            }
        }
    }

    /// <summary>The first tab again (a page loaded for another item).</summary>
    public void Reset()
    {
        Opened++;
        Back.IsEnabled = true; // a save of the item before may still hold it
        Message.Hide();
        Fields.Clear();
        if (Tabs.Items.Count > 0)
        {
            Tabs.SelectedIndex = 0;
        }
    }
}
