using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Sessions;

namespace MatGate.Controls;

/// <summary>
/// "Liste | Kacheln": every list of connections has this switch (as MatGate in the browser has). The page says which setting it reads and
/// writes, so each remembers its own.
/// </summary>
public sealed class ViewSwitch : StackPanel
{
    private readonly ToggleButton _list = Choice("list", T("Liste", "List"));
    private readonly ToggleButton _tiles = Choice("grid", T("Kacheln", "Tiles"));

    public ViewSwitch(bool asTiles)
    {
        VerticalAlignment = VerticalAlignment.Center;
        var frame = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(3), Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _list, _tiles } } };
        frame.Use(Border.BackgroundProperty, "Mat.Surface2");
        Children.Add(frame);
        AsTiles = asTiles;
        Mark();
        _list.Click += (_, _) => Choose(false);
        _tiles.Click += (_, _) => Choose(true);
    }

    /// <summary>The person chose the other one.</summary>
    public event EventHandler? Changed;

    public bool AsTiles { get; private set; }

    public ToggleButton ListChoice => _list;

    public ToggleButton TilesChoice => _tiles;

    private void Choose(bool tiles)
    {
        var changed = AsTiles != tiles;
        AsTiles = tiles;
        Mark(); // also after a click on the chosen one, which a toggle would switch off
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Mark()
    {
        _list.IsChecked = !AsTiles;
        _tiles.IsChecked = AsTiles;
    }

    private static ToggleButton Choice(string icon, string text)
    {
        var choice = new ToggleButton { Padding = new Thickness(10, 5), BorderThickness = new Thickness(0), Content = new IconLabel { Icon = icon, Text = text } };
        choice.Use(BackgroundProperty, "Mat.Surface2"); // the ground of the switch; the chosen one is filled by its look
        AutomationProperties.SetName(choice, text);
        return choice;
    }
}

/// <summary>Tiles side by side, as many as fit, all equally wide (a page and a list of tiles).</summary>
public sealed class TilePanel : WrapPanel
{
    /// <summary>The narrowest a tile gets before the next line begins.</summary>
    public double MinTileWidth { get; set; } = 270;

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsInfinity(constraint.Width) && constraint.Width > 0)
        {
            ItemWidth = Math.Floor(constraint.Width / Math.Max(1, Math.Floor(constraint.Width / MinTileWidth)));
        }

        return base.MeasureOverride(constraint);
    }
}

/// <summary>How a connection looks: a compact line of a list or a tile, the same on Home and in "Verbindungen".</summary>
public static class ConnectionCards
{
    private const double WideRow = 720;

    /// <summary>One line: name and address, kind, folder, last use, the star and <paramref name="end"/> (a button).</summary>
    public static Control Row(RemoteConnection connection, Action<string> showError, Control? end = null)
    {
        var folder = Column(LibraryService.FolderPath(connection.FolderId), 150);
        var used = Column(connection.LastUsed is { } at ? Formats.When(at) : "", 120);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto,Auto"), MinHeight = 36 };
        row.Children.Add(new KindSign(connection.Protocol, 32));
        row.Children.Add(Ui.Cell(NameAndAddress(connection, true), 0, 1));
        row.Children.Add(Ui.Cell(new Border { Width = 96, Child = Badge(connection) }, 0, 2));
        row.Children.Add(Ui.Cell(folder, 0, 3));
        row.Children.Add(Ui.Cell(IsOpen(connection) ? new Border { Width = 120, Child = OpenMark() } : used, 0, 4));
        row.Children.Add(Ui.Cell(Star(connection, showError), 0, 5));
        if (end is not null)
        {
            row.Children.Add(Ui.Cell(end, 0, 6));
        }

        // a narrow window: the name keeps the room, folder and last use go
        row.SizeChanged += (_, e) => folder.IsVisible = used.IsVisible = e.NewSize.Width >= WideRow;
        ToolTip.SetTip(row, connection.Notes.Length > 0 ? connection.Notes : null);
        return row;
    }

    /// <summary>A tile: name and address beside the icon, below it the kind and whether it is open or when it was used last.</summary>
    public static Control Tile(RemoteConnection connection, Action<string> showError, Control? end = null)
    {
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0), MinHeight = 26 };
        foot.Children.Add(Ui.Docked(Badge(connection), Dock.Left));
        if (end is not null)
        {
            foot.Children.Add(Ui.Docked(end, Dock.Right));
        }

        Control state = IsOpen(connection) ? OpenMark()
            : Muted(connection.LastUsed is { } used ? Formats.When(used) : LibraryService.FolderPath(connection.FolderId));
        state.HorizontalAlignment = HorizontalAlignment.Right;
        state.Margin = new Thickness(8, 0, end is null ? 4 : 8, 0);
        foot.Children.Add(state);

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        head.Children.Add(new KindSign(connection.Protocol, 40));
        head.Children.Add(Ui.Cell(NameAndAddress(connection, false), 0, 1));
        var star = Star(connection, showError);
        star.VerticalAlignment = VerticalAlignment.Top;
        head.Children.Add(Ui.Cell(star, 0, 2));
        var tile = new StackPanel { Children = { head, foot } };
        ToolTip.SetTip(tile, connection.Notes.Length > 0 ? connection.Notes : null);
        return tile;
    }

    /// <summary>A connection of a MatGate server as one line: as <see cref="Row(RemoteConnection, Action{string}, Control?)"/>, with its folder there; an eye when it may only be watched.</summary>
    public static Control Row(MatgateConnectionItem item, Control? end = null)
    {
        var folder = Column(item.Folder.Replace("/", " › "), 220);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto"), MinHeight = 36 };
        row.Children.Add(new KindSign(item.ProtocolKind ?? ConnectionProtocol.Rdp, 32));
        row.Children.Add(Ui.Cell(NameAndAddress(item.Name, Details(item, true)), 0, 1));
        row.Children.Add(Ui.Cell(new Border { Width = 96, Child = Badge(item.ProtocolKind ?? ConnectionProtocol.Rdp) }, 0, 2));
        row.Children.Add(Ui.Cell(folder, 0, 3));
        row.Children.Add(Ui.Cell(new Border { Width = 80, Child = State(item) }, 0, 4));
        if (end is not null)
        {
            row.Children.Add(Ui.Cell(end, 0, 5));
        }

        row.SizeChanged += (_, e) => folder.IsVisible = e.NewSize.Width >= WideRow;
        ToolTip.SetTip(row, item.Notes.Length > 0 ? item.Notes : null);
        return row;
    }

    /// <summary>A connection of a MatGate server as a tile.</summary>
    public static Control Tile(MatgateConnectionItem item, Control? end = null)
    {
        var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0), MinHeight = 26 };
        foot.Children.Add(Ui.Docked(Badge(item.ProtocolKind ?? ConnectionProtocol.Rdp), Dock.Left));
        if (end is not null)
        {
            foot.Children.Add(Ui.Docked(end, Dock.Right));
        }

        var state = State(item) ?? Muted(item.Folder.Replace("/", " › "));
        state.HorizontalAlignment = HorizontalAlignment.Right;
        state.Margin = new Thickness(8, 0, end is null ? 4 : 8, 0);
        foot.Children.Add(state);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        head.Children.Add(new KindSign(item.ProtocolKind ?? ConnectionProtocol.Rdp, 40));
        head.Children.Add(Ui.Cell(NameAndAddress(item.Name, Details(item, false)), 0, 1));
        var tile = new StackPanel { Children = { head, foot } };
        ToolTip.SetTip(tile, item.Notes.Length > 0 ? item.Notes : null);
        return tile;
    }

    private static string Details(MatgateConnectionItem item, bool withUser)
    {
        var user = item.UsesCredential ? item.CredentialName : item.Domain.Length > 0 && item.UserName.Length > 0 ? $"{item.Domain}\\{item.UserName}" : item.UserName;
        return Protocols.Address(item) + (withUser && user.Length > 0 ? " · " + user : "");
    }

    private static Control? State(MatgateConnectionItem item)
    {
        if (SessionHub.OpenSessions.Any(view => view.Connection.MatgateConnectionId == item.Id && view.IsConnected))
        {
            return OpenMark();
        }

        if (!item.IsWatchOnly)
        {
            return null;
        }

        var eye = new MatIcon { Icon = "eye", Size = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(eye, T("Nur ansehen", "View only"));
        return eye;
    }

    public static bool IsOpen(RemoteConnection connection) => SessionHub.OpenSessions.Any(view => view.Connection.Id == connection.Id && view.IsConnected);

    private static StackPanel NameAndAddress(RemoteConnection connection, bool withUser)
    {
        var details = Protocols.Address(connection);
        if (withUser && SessionTargets.LoginOf(connection) is { UserName.Length: > 0 } login)
        {
            details += " · " + (login.Domain.Length > 0 ? $"{login.Domain}\\{login.UserName}" : login.UserName);
        }

        return NameAndAddress(connection.Name, details);
    }

    private static StackPanel NameAndAddress(string title, string details)
    {
        var name = Ui.Text(title, weight: FontWeight.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        return new StackPanel { Margin = new Thickness(12, 0), Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, Muted(details) } };
    }

    private static Border Badge(RemoteConnection connection)
    {
        var badge = Badge(connection.Protocol);
        if (connection.Via == ConnectVia.Matgate)
        {
            ToolTip.SetTip(badge, T("über MatGate-Server", "via MatGate server"));
        }

        return badge;
    }

    private static Border Badge(ConnectionProtocol protocol) =>
        new Border { Child = new TextBlock { Text = Protocols.NameOf(protocol) }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center }.Themed("MatBadge.Soft");

    private static TextBlock Muted(string text)
    {
        var block = Ui.Text(text, "MatText.Muted");
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        return block;
    }

    private static Border Column(string text, double width) => new() { Width = width, Padding = new Thickness(0, 0, 10, 0), Child = Muted(text) };

    private static StackPanel OpenMark()
    {
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        dot.Use(Shape.FillProperty, "Mat.Success");
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, Muted(T("offen", "open")) } };
    }

    private static Button Star(RemoteConnection connection, Action<string> showError)
    {
        var star = new Button { Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Center, Content = new MatIcon { Icon = "star", Size = 16, IsFilled = connection.IsFavorite } }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(star, connection.IsFavorite ? T("Aus den Favoriten nehmen", "Remove from favorites") : T("Zu den Favoriten", "Add to favorites"));
        ToolTip.SetTip(star, connection.IsFavorite ? T("Favorit – zum Entfernen klicken", "Favorite – click to remove") : T("Als Favorit markieren", "Mark as favorite"));
        star.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        star.Click += (_, e) =>
        {
            e.Handled = true;
            try
            {
                LibraryService.SetFavorite(connection.Id, !connection.IsFavorite);
            }
            catch (BusinessException exception)
            {
                showError(exception.Message);
            }
        };
        return star;
    }
}
