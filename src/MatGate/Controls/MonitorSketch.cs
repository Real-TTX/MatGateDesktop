using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Matgate.Display;
using MatDesktop;

namespace MatGate.Controls;

/// <summary>
/// The monitors of this computer as they stand (like the display settings of Windows and macOS), each a tile with its number and size to
/// click on and off.
/// </summary>
public sealed class MonitorSketch : Canvas
{
    /// <summary>How wide the picture is (its panel too: the buttons below keep their texts).</summary>
    public const double SketchWidth = 400;

    private const double SketchHeight = 150;
    private const double Gap = 4;

    private readonly List<Tile> _tiles = [];

    /// <summary>A tile was clicked on or off.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>The monitors shown, in the order of their numbers.</summary>
    public IReadOnlyList<ScreenMonitor> Monitors { get; private set; } = [];

    /// <summary>The numbers of the chosen monitors (1 = the first).</summary>
    public IReadOnlyList<int> Selected => [.. _tiles.Select((tile, index) => (tile, number: index + 1)).Where(item => item.tile.IsChecked == true).Select(item => item.number)];

    /// <summary>The tiles, in the order of the numbers (tests).</summary>
    internal IReadOnlyList<ToggleButton> Tiles => _tiles;

    /// <summary>"1: 2560 × 1440 · Hauptmonitor".</summary>
    public static string Label(int number, ScreenMonitor monitor) => $"{number}: {monitor.Width} × {monitor.Height}{(monitor.Primary ? T(" · Hauptmonitor", " · primary monitor") : "")}";

    /// <summary>Shows these monitors, the ones with these numbers chosen.</summary>
    public void Show(IReadOnlyList<ScreenMonitor> monitors, IReadOnlyCollection<int> selected)
    {
        Monitors = monitors;
        _tiles.Clear();
        Children.Clear();
        if (monitors.Count == 0)
        {
            return;
        }

        var (left, top) = (monitors.Min(monitor => monitor.Left), monitors.Min(monitor => monitor.Top));
        var (width, height) = (monitors.Max(monitor => monitor.Left + monitor.Width) - left, monitors.Max(monitor => monitor.Top + monitor.Height) - top);
        var scale = Math.Min(SketchWidth / width, SketchHeight / height);
        Width = SketchWidth;
        Height = Math.Ceiling(height * scale);
        var indent = (SketchWidth - width * scale) / 2;
        for (var index = 0; index < monitors.Count; index++)
        {
            var monitor = monitors[index];
            var tile = new Tile(index + 1, monitor, monitor.Width * scale - Gap, monitor.Height * scale - Gap) { IsChecked = selected.Contains(index + 1) };
            tile.IsCheckedChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
            SetLeft(tile, indent + (monitor.Left - left) * scale + Gap / 2);
            SetTop(tile, (monitor.Top - top) * scale + Gap / 2);
            _tiles.Add(tile);
            Children.Add(tile);
        }
    }

    /// <summary>One monitor: quiet with a thin line; chosen, the accent's soft colour with an accent line (as the picture quality's cards).</summary>
    private sealed class Tile : ToggleButton
    {
        private readonly Border _frame = new() { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5) };
        private readonly TextBlock _number;

        public Tile(int number, ScreenMonitor monitor, double width, double height)
        {
            Theme = Avalonia.Application.Current?.FindResource("MatButton.Ghost") as Avalonia.Styling.ControlTheme;
            Padding = new Thickness(0);
            MinWidth = 0;
            MinHeight = 0;
            Width = Math.Max(24, width);
            Height = Math.Max(24, height);
            CornerRadius = new CornerRadius(8);
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            _number = new TextBlock { Text = $"{number}", FontSize = 20, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _number } };
            if (Width >= 84 && Height >= 52)
            {
                var size = Ui.Colored($"{monitor.Width} × {monitor.Height}", "Mat.TextMuted", 11);
                size.HorizontalAlignment = HorizontalAlignment.Center;
                text.Children.Add(size);
            }

            _frame.Child = text;
            Content = _frame;
            AutomationProperties.SetName(this, $"Monitor {Label(number, monitor)}");
            ToolTip.SetTip(this, $"Monitor {Label(number, monitor)}");
            IsCheckedChanged += (_, _) => Paint();
            Paint();
        }

        private void Paint()
        {
            var chosen = IsChecked == true;
            _frame.Use(Border.BackgroundProperty, chosen ? "Mat.AccentSoft" : "Mat.Surface");
            _frame.Use(Border.BorderBrushProperty, chosen ? "Mat.Accent" : "Mat.Border");
            _number.Use(TextBlock.ForegroundProperty, chosen ? "Mat.AccentText" : "Mat.Text");
        }
    }
}
