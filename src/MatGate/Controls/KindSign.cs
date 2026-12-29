using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatGate.Core.Models;

namespace MatGate.Controls;

/// <summary>
/// The sign of a connection: the symbol of its kind, white on the colour of the kind. The same symbols and colours as on MatGate's page
/// (matgate.css <c>--proto-…</c>, HtmlViews.Icon) and in the app for iPhone (ProtocolSign) – the owner wants them everywhere (24.12.2026).
/// This file is the one place of MatGate with colours of its own (UiTests: No_window_writes_a_colour_of_its_own); everything else takes them from the theme.
/// </summary>
public sealed class KindSign : Control
{
    /// <summary>From this size on there is room for the letters that tell the three databases apart.</summary>
    private const double TagFrom = 28;

    private readonly ConnectionProtocol _kind;
    private readonly double _size;

    public KindSign(ConnectionProtocol kind, double size)
    {
        _kind = kind;
        _size = size;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public ConnectionProtocol Kind => _kind;

    /// <summary>The colour of a kind in the light and in the dark look.</summary>
    public static Color ColourOf(ConnectionProtocol kind, bool isDark) => Color.Parse(kind switch
    {
        ConnectionProtocol.Rdp => isDark ? "#5b9bff" : "#2f7cf6",
        ConnectionProtocol.Vnc => isDark ? "#cf7bf5" : "#b04be0",
        ConnectionProtocol.Ssh => isDark ? "#a08bff" : "#7a5cf0",
        ConnectionProtocol.Sftp => isDark ? "#f5a53a" : "#e8890c",
        ConnectionProtocol.Ftp => isDark ? "#f0935f" : "#d9662b",
        ConnectionProtocol.Smb => isDark ? "#3fcb92" : "#12a06a",
        ConnectionProtocol.WebDav => isDark ? "#45c9c3" : "#0f9f9a",
        ConnectionProtocol.Web => isDark ? "#3bb8ea" : "#0b93c9",
        ConnectionProtocol.MsSql => isDark ? "#f5776e" : "#e0483e",
        ConnectionProtocol.MySql => isDark ? "#3fbdd0" : "#0b8a9e",
        ConnectionProtocol.Postgres => isDark ? "#7fa1f5" : "#4a74d9",
        _ => isDark ? "#5bc2a8" : "#0a7d57", // Desk and Agent: MatGate's own colour, as on its page
    });

    /// <summary>The letters on the sign of a database: the three share a symbol.</summary>
    public static string? TagOf(ConnectionProtocol kind) => kind switch
    {
        ConnectionProtocol.MsSql => "MS",
        ConnectionProtocol.MySql => "My",
        ConnectionProtocol.Postgres => "PG",
        _ => null,
    };

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize) => new(_size, _size);

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var isDark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var colour = ColourOf(_kind, isDark);
        var tile = new Rect((Bounds.Width - _size) / 2, (Bounds.Height - _size) / 2, _size, _size);
        context.DrawRectangle(Ground(colour, isDark), null, new RoundedRect(tile, _size * 0.24));

        // small signs (a row of the tree, a tab) need a larger symbol to be readable
        var side = _size * (_size < TagFrom ? 0.66 : 0.56);
        var (lines, area) = SymbolOf(_kind);
        using (context.PushTransform(Matrix.CreateScale(side / 24, side / 24) * Matrix.CreateTranslation(tile.Center.X - (side / 2), tile.Center.Y - (side / 2))))
        {
            if (area is not null)
            {
                context.DrawGeometry(Brushes.White, null, area);
            }

            if (lines is not null)
            {
                context.DrawGeometry(null, new Pen(Brushes.White, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), lines);
            }
        }

        if (TagOf(_kind) is { } tag && _size >= TagFrom)
        {
            DrawTag(context, tag, colour, tile);
        }
    }

    // The letters in the lower right corner, over the edge of the sign, on the ground of the card.
    private void DrawTag(DrawingContext context, string tag, Color colour, Rect tile)
    {
        var ground = this.TryFindResource("Mat.Surface", ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.Transparent;
        var family = GetValue(TextBlock.FontFamilyProperty);
        var text = new FormattedText(tag, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(family, weight: FontWeight.Bold), Math.Max(8, _size * 0.24),
            new SolidColorBrush(colour));
        var box = new Rect(tile.Right - text.Width - 2, tile.Bottom - text.Height + 2, text.Width + 6, text.Height + 1);
        context.DrawRectangle(ground, null, new RoundedRect(box, 4));
        context.DrawText(text, new Point(box.X + 3, box.Y + 0.5));
    }

    // From a little lighter to a little darker, in the dark look deeper: white stays readable on it.
    private static LinearGradientBrush Ground(Color colour, bool isDark) => new()
    {
        StartPoint = new RelativePoint(0.2, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.8, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(isDark ? Mix(colour, 0, 0.10) : Mix(colour, 255, 0.16), 0),
            new GradientStop(isDark ? Mix(colour, 0, 0.38) : Mix(colour, 0, 0.18), 1),
        },
    };

    // A colour with so much white (255) or black (0) in it.
    private static Color Mix(Color colour, byte other, double part)
    {
        byte Channel(byte value) => (byte)Math.Round((value * (1 - part)) + (other * part));
        return Color.FromRgb(Channel(colour.R), Channel(colour.G), Channel(colour.B));
    }

    private static readonly Dictionary<string, (Geometry? Lines, Geometry? Area)> Symbols = [];

    /// <summary>The symbol of a kind on the grid of 24: what is drawn as lines and what is filled (the drawings of MatGate's page).</summary>
    private static (Geometry? Lines, Geometry? Area) SymbolOf(ConnectionProtocol kind)
    {
        var (lines, area) = kind switch
        {
            ConnectionProtocol.Rdp => ("", "M3 5.6 10.4 4.6v6.8H3z M11.6 4.4 21 3v8.4h-9.4z M3 12.6h7.4v6.8L3 18.4z M11.6 12.6H21V21l-9.4-1.4z"),
            ConnectionProtocol.Vnc or ConnectionProtocol.Agent => ("M5 4h14a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2z M8 21h8 M12 17v4", ""),
            ConnectionProtocol.Ssh => ("M4 7l5 5-5 5 M12 18h8", ""),
            ConnectionProtocol.Sftp => ("M3 8a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z M10 12h4a1 1 0 0 1 1 1v3a1 1 0 0 1-1 1h-4a1 1 0 0 1-1-1v-3a1 1 0 0 1 1-1z M10.5 12v-1.5a1.5 1.5 0 0 1 3 0V12", ""),
            ConnectionProtocol.Ftp => ("M4 17v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2 M7 9l5-5 5 5 M12 4v12 M8 13l4 4 4-4", ""),
            ConnectionProtocol.Smb => ("M6 4h12a2 2 0 0 1 2 2v2a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2z M6 14h12a2 2 0 0 1 2 2v2a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2v-2a2 2 0 0 1 2-2z M8 7h.01 M8 17h.01 M12 10v4 M9 12h6", ""),
            ConnectionProtocol.WebDav => ("M17.5 19H8a5 5 0 1 1 1.5-9.8 6 6 0 0 1 11 3.8 3.5 3.5 0 0 1-3 6z", ""),
            ConnectionProtocol.Web => ("M22 12a10 10 0 0 1-20 0 10 10 0 0 1 20 0z M2 12h20 M12 2a15 15 0 0 1 0 20 M12 2a15 15 0 0 0 0 20", ""),
            ConnectionProtocol.MsSql or ConnectionProtocol.MySql or ConnectionProtocol.Postgres =>
                ("M19 5a7 3 0 0 1-14 0 7 3 0 0 1 14 0z M5 5v14c0 1.7 3.1 3 7 3s7-1.3 7-3V5 M5 12c0 1.7 3.1 3 7 3s7-1.3 7-3", ""),
            // two computers: remote support is MatDesk's own, MatGate's page has no symbol for it (the app: display.2)
            _ => ("M4 3h9a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1z M6 15h2 M18 9h2a1 1 0 0 1 1 1v6a1 1 0 0 1-1 1h-8a1 1 0 0 1-1-1v-1 M13 21h6 M16 17v4", ""),
        };
        var key = lines + area;
        if (!Symbols.TryGetValue(key, out var symbol))
        {
            Symbols[key] = symbol = (lines.Length > 0 ? Geometry.Parse(lines) : null, area.Length > 0 ? Geometry.Parse(area) : null);
        }

        return symbol;
    }
}
