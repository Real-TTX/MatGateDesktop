using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Sessions;

namespace MatGate.Pages;

/// <summary>
/// "Home", the page MatGate starts with: a search over all connections (Enter opens the first one found), the open sessions, the
/// favourites and what was used last - as tiles or as a list, one click opens. Without either of them every connection, without
/// connections the way to the first one.
/// </summary>
public sealed class HomePage : UserControl
{
    private const int RecentCount = 8;
    private const int FoundCount = 24;

    private readonly TextBox _search = new() { MinHeight = 44, FontSize = MatTokens.Type.FsLg, Watermark = T("Verbindung suchen", "Search a connection") };
    private readonly StackPanel _sections = new() { Spacing = 26 };
    private readonly InfoBar _message = new();
    private readonly ViewSwitch _view = new(SettingsService.Get().HomeAsTiles);
    private readonly Button _new = Ui.Button("plus", T("Neue Verbindung", "New connection"), "MatButton.Primary");
    private RemoteConnection? _first;

    public HomePage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _search.Themed("MatSearchBox");
        AutomationProperties.SetName(_search, _search.Watermark!);
        _search.TextChanged += (_, _) => Refresh();
        _search.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _search.Text is { Length: > 0 } && _first is { } connection)
            {
                e.Handled = true;
                await OpenAsync(connection);
            }
            else if (e.Key == Key.Escape && _search.Text is { Length: > 0 })
            {
                e.Handled = true;
                _search.Text = "";
            }
        };
        _new.Click += (_, _) => Ui.MainOf(this)?.ShowConnectionForm(null);
        _view.Changed += (_, _) =>
        {
            SettingsService.Remember(settings => settings with { HomeAsTiles = _view.AsTiles });
            Refresh();
        };

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        head.Children.Add(Ui.Docked(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { _view, _new } }, Dock.Right));
        head.Children.Add(new TextBlock { Text = "Home" }.Themed("MatText.PageTitle"));
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Margin = new Thickness(36, 28, 36, 28), MaxWidth = 1500, Children = { head, _search, _message, new Border { Height = 24 }, _sections } },
        };
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    public TextBox SearchBox => _search;

    public ViewSwitch View => _view;

    public InfoBar Message => _message;

    /// <summary>What the page shows now: the title of each section and its cards (tests).</summary>
    public IReadOnlyList<(string Title, IReadOnlyList<Button> Cards)> Sections { get; private set; } = [];

    public void ShowMessage(string text, InfoSeverity severity) => _message.Show(text, severity);

    public void Refresh()
    {
        var shown = new List<(string, IReadOnlyList<Button>)>();
        _sections.Children.Clear();
        _new.IsVisible = !AccessPolicy.IsConfigurationLocked;
        var term = (_search.Text ?? "").Trim();
        var all = LibraryService.Connections().Count;
        _search.IsVisible = _view.IsVisible = all > 0;
        _first = null;

        if (term.Length > 0)
        {
            var found = LibraryService.Query(new ConnectionQuery { Search = term, PageSize = FoundCount });
            _first = found.Items.FirstOrDefault();
            if (found.Items.Count == 0)
            {
                _sections.Children.Add(new EmptyState("search", T("Nichts gefunden", "Nothing found"), T("Keine Verbindung passt dazu.", "No connection matches.")));
            }
            else
            {
                Add(T("Treffer", "Found"), found.Items.Select(Card), found.Total > found.Items.Count);
            }
        }
        else
        {
            var open = SessionHub.OpenSessions;
            var favorites = LibraryService.Query(new ConnectionQuery { FavoritesOnly = true, PageSize = 100 }).Items;
            var recent = LibraryService.Connections().Where(connection => connection.LastUsed is not null && !connection.IsFavorite)
                .OrderByDescending(connection => connection.LastUsed).Take(RecentCount).ToList();
            if (open.Count > 0)
            {
                Add(T("Offene Sitzungen", "Open sessions"), open.Select(SessionCard));
            }

            if (favorites.Count > 0)
            {
                Add(T("Favoriten", "Favorites"), favorites.Select(Card));
            }

            if (recent.Count > 0)
            {
                Add(T("Zuletzt verwendet", "Used last"), recent.Select(Card), all > favorites.Count + recent.Count);
            }

            if (all == 0)
            {
                Button? first = null;
                if (!AccessPolicy.IsConfigurationLocked)
                {
                    first = Ui.Button("plus", T("Neue Verbindung", "New connection"), "MatButton.Primary");
                    first.Click += (_, _) => Ui.MainOf(this)?.ShowConnectionForm(null);
                    _new.IsVisible = false; // once is enough
                }

                _sections.Children.Add(new EmptyState("monitor", T("Noch keine Verbindung", "No connection yet"), T("Lege deine erste Verbindung an.", "Create your first connection."), first));
            }
            else if (favorites.Count == 0 && recent.Count == 0)
            {
                Add(T("Verbindungen", "Connections"), LibraryService.Query(new ConnectionQuery { PageSize = FoundCount }).Items.Select(Card), all > FoundCount);
            }
        }

        Sections = shown;

        void Add(string title, IEnumerable<Button> cards, bool more = false)
        {
            var buttons = cards.ToList();
            shown.Add((title, buttons));
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            if (more)
            {
                var link = new Button { Content = T("Alle Verbindungen", "All connections"), VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Link");
                link.Click += (_, _) => Ui.MainOf(this)?.ShowConnections();
                head.Children.Add(Ui.Docked(link, Dock.Right));
            }

            head.Children.Add(new TextBlock { Text = title }.Themed("MatText.SectionTitle"));
            Panel cardsPanel = _view.AsTiles ? new TilePanel { Margin = new Thickness(0, 0, -12, 0) } : new StackPanel();
            foreach (var button in buttons)
            {
                button.Margin = _view.AsTiles ? new Thickness(0, 0, 12, 12) : new Thickness(0, 0, 0, 4);
                button.Padding = _view.AsTiles ? new Thickness(14, 12) : new Thickness(10, 5);
                cardsPanel.Children.Add(button);
            }

            _sections.Children.Add(new StackPanel { Children = { head, cardsPanel } });
        }
    }

    private Button Card(RemoteConnection connection)
    {
        var card = new Button { Content = _view.AsTiles ? ConnectionCards.Tile(connection, ShowError) : ConnectionCards.Row(connection, ShowError) }.Themed("MatGate.Card");
        AutomationProperties.SetName(card, F("{0} verbinden", "Connect {0}", connection.Name));
        card.Click += async (_, _) => await OpenAsync(connection);
        var edit = new MenuItem { Header = T("Bearbeiten", "Edit") };
        edit.Click += (_, _) => Ui.MainOf(this)?.ShowConnectionForm(connection.Id);
        var open = new MenuItem { Header = T("Verbinden", "Connect") };
        open.Click += async (_, _) => await OpenAsync(connection);
        card.ContextMenu = new ContextMenu { ItemsSource = new[] { open, edit } };
        return card;
    }

    private static Button SessionCard(SessionView view)
    {
        var name = Ui.Text(view.Connection.Name, weight: Avalonia.Media.FontWeight.SemiBold);
        name.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        var row = new DockPanel();
        row.Children.Add(Ui.Docked(ConnectionCards.ProtocolTile(view.Connection.Protocol, 36, 18), Dock.Left));
        row.Children.Add(new StackPanel { Margin = new Thickness(12, 0), Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, Ui.Text(view.StateText, "MatText.Muted") } });
        var card = new Button { Content = row }.Themed("MatGate.Card");
        AutomationProperties.SetName(card, F("Sitzung {0} zeigen", "Show session {0}", view.Connection.Name));
        card.Click += (_, _) => SessionHub.Show(view);
        return card;
    }

    // A connection that is open already is shown, not opened a second time.
    private async Task OpenAsync(RemoteConnection connection)
    {
        if (SessionHub.OpenSessions.FirstOrDefault(view => view.Connection.Id == connection.Id) is { } open)
        {
            SessionHub.Show(open);
            return;
        }

        try
        {
            await SessionLauncher.OpenAsync(connection, Ui.WindowOf(this));
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message);
        }
    }

    private void ShowError(string text) => _message.Show(text, InfoSeverity.Error);

    private void Subscribe()
    {
        LibraryService.Changed += OnChanged;
        SessionHub.Changed += OnChanged;
    }

    private void Unsubscribe()
    {
        LibraryService.Changed -= OnChanged;
        SessionHub.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);
}
