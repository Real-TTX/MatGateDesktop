using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Matgate.Display;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Sessions;

/// <summary>
/// "Anzeige" of a running remote desktop, as Matgate's web app has it: the size (fit the window, as on the server, a fixed size), the
/// picture quality (Flüssig, Mittel, Wenig Daten, Schnellste Reaktion), the sound and the numbers in the picture - all while it runs. A
/// session on Matgate changes its encoder at once; a direct one (the picture comes as the server draws it) changes its colours at the
/// next connect, and offers to connect again now. The choice is kept with the connection. The way the session goes is shown next to its
/// name: direct, über Matgate (its relay) or as a session on Matgate.
/// </summary>
public sealed partial class SessionView
{
    private static (string Name, string Title, string Hint)[] Qualities =>
    [
        ("auto", T("Flüssig", "Smooth"), T("60 Bilder/s", "60 fps")),
        ("medium", T("Mittel", "Medium"), T("30 Bilder/s", "30 fps")),
        ("low", T("Wenig Daten", "Low data"), T("20 Bilder/s", "20 fps")),
        ("fast", T("Schnellste Reaktion", "Fastest response"), T("weniger Farben", "fewer colors")),
        (UltraLow.Name, T("Ultra sparsam", "Ultra low"), T("halbe Auflösung", "half the resolution")),
    ];

    private static readonly string[] FixedSizes = ["1280x720", "1366x768", "1600x900", "1920x1080", "2560x1440"];

    private readonly Button _display = new();
    private readonly ToggleButton _sound = new();
    private readonly Border _route = new();
    private readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ComboBox _sizeChoice = new() { MinWidth = 240, ItemsSource = new[] { T("An Fenster anpassen", "Fit to window"), T("Wie am Server", "Like the server"), T("Feste Auflösung", "Fixed resolution") } };
    private readonly ComboBox _fixedChoice = new() { MinWidth = 160, ItemsSource = FixedSizes.Select(size => size.Replace("x", " × ")).ToList() };
    private readonly List<QualityCard> _qualityCards = [];
    private readonly InfoBar _qualityNote = new();
    private readonly Button _reconnectNow = Ui.Button("refresh", T("Jetzt neu verbinden", "Reconnect now"), "MatButton.Primary");
    private readonly ToggleSwitch _soundSwitch = new() { OnContent = "", OffContent = "" };
    private readonly AudioPlayer _audio = new();
    private string _quality = "auto";
    private string _resolution = "auto";
    private bool _soundOn;
    private bool _choosing;

    /// <summary>The way the session goes, short: "Direkt", "Über Matgate · Home", "Auf Matgate · Home" (the status, the bars, tests).</summary>
    internal string RouteText()
    {
        if (IsDesk)
        {
            return $"Desk · {(DeskServers.Resolve(_connection.DeskAccountId, _connection.DeskServerUrl)?.Name ?? T("Desk-Server", "Desk server"))}";
        }

        if (_connection.Via == ConnectVia.Direct)
        {
            return T("Direkt", "Direct");
        }

        var name = _connection.MatgateAccountId is { } id && MatgateService.Find(id) is { } account ? account.Name : T("MatGate-Server", "MatGate server");
        return _connection.SessionOnMatgate ? F("Auf MatGate-Server · {0}", "On MatGate server · {0}", name) : F("Über MatGate-Server · {0}", "Via MatGate server · {0}", name);
    }

    /// <summary>The quality the session runs with ("auto", "medium", "low", "fast", "ultra"; tests).</summary>
    internal string QualityName => _quality;

    /// <summary>The sound plays (tests).</summary>
    internal bool IsSoundOn => _soundOn;

    /// <summary>The name, the way it goes and "Anzeige" in the bar above the session (tests: nothing overlaps).</summary>
    /// <summary>The backend and the pictures so far (tests against a real server).</summary>
    internal IScreenBackend? BackendForE2E => _backend;

    internal long PicturesForE2E => Volatile.Read(ref _frames);

    internal (Control Title, Control Route, Control Display) BarParts => (_title, _route, _display);

    private static string QualityTitle(string name) => Qualities.FirstOrDefault(quality => quality.Name == name).Title ?? T("Flüssig", "Smooth");

    private static string QualityOf(SessionQuality quality) => quality switch
    {
        SessionQuality.Medium => "medium",
        SessionQuality.Low => "low",
        SessionQuality.Fast => "fast",
        _ => "auto",
    };

    private static SessionQuality QualityOf(string name) => name switch
    {
        "medium" => SessionQuality.Medium,
        "low" => SessionQuality.Low,
        "fast" => SessionQuality.Fast,
        _ => SessionQuality.Auto,
    };

    /// <summary>The name and the way it goes, left in the bar.</summary>
    private Control BuildTitle()
    {
        _title.Text = _connection.Name;
        _title.Use(TextBlock.ForegroundProperty, "Mat.Text");
        var (icon, text, tone) = IsDesk ? ("share", "Desk", "Mat.AccentText")
            : _connection.Via == ConnectVia.Direct
            ? ("link", T("Direkt", "Direct"), "Mat.TextMuted")
            : _connection.SessionOnMatgate ? ("server", T("Sitzung auf MatGate-Server", "Session on MatGate server"), "Mat.AccentText") : ("route", T("Über MatGate-Server", "Via MatGate server"), "Mat.AccentText");
        _routeLabel = new IconLabel { Icon = icon, Text = text };
        _routeLabel.Use(TemplatedControl.ForegroundProperty, tone);
        _route.Child = _routeLabel;
        _route.Padding = new Thickness(8, 2);
        _route.CornerRadius = new CornerRadius(999);
        _route.VerticalAlignment = VerticalAlignment.Center;
        _route.Use(Border.BackgroundProperty, _connection.Via == ConnectVia.Direct && !IsDesk ? "Mat.Bg" : "Mat.AccentSoft");
        ToolTip.SetTip(_route, RouteText());
        AutomationProperties.SetName(_route, RouteText());
        // The name gives way (shortened with "…"), the way stays whole right after it; nothing reaches into the buttons.
        _route.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(_route, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Children = { _title, _route },
        };
    }

    /// <summary>The room the name and the way keep in the bar: the way whole, the name up to 120 (longer names are shortened).</summary>
    private double TitleRoom()
    {
        var typeface = new Typeface(_title.FontFamily, _title.FontStyle, _title.FontWeight);
        using var name = new TextLayout(_title.Text ?? "", typeface, _title.FontSize, null);
        return Math.Min(Math.Ceiling(name.Width), 120) + _route.Margin.Left + _route.DesiredSize.Width;
    }

    /// <summary>"Anzeige" and "Ton" in the bar (remote desktops only).</summary>
    private void BuildDisplay()
    {
        _quality = UltraLow.IsChosen(_connection) ? UltraLow.Name : QualityOf(_connection.Quality);
        _resolution = _connection.Resolution;
        _soundOn = _connection.PlaySound && HasSound;

        _display.Click += (_, _) => ShowDisplayChoice();
        _display.Flyout = new Flyout { Content = BuildDisplayPanel(), Placement = PlacementMode.BottomEdgeAlignedRight };
        _display.Flyout.Opened += (_, _) => ShowDisplayChoice();
        AutomationProperties.SetName(_display, T("Anzeige", "Display"));
        ToolTip.SetTip(_display, T("Größe, Bildqualität, Ton und Leistungsanzeige", "Size, picture quality, sound and performance display"));
        ShowDisplayLabel();

        _sound.IsChecked = _soundOn;
        _sound.IsVisible = HasSound;
        AutomationProperties.SetName(_sound, T("Ton", "Sound"));
        _sound.IsCheckedChanged += (_, _) => SetSound(_sound.IsChecked == true);
        ShowSoundLabel();
    }

    /// <summary>The sound of the other computer can play here.</summary>
    private bool HasSound => _connection.Protocol == ConnectionProtocol.Rdp || (IsAgent && _connection.Kind == ConnectionKind.Screen);

    private void ShowDisplayLabel() => _display.Content = new IconLabel { Icon = "sliders", Text = F("Anzeige: {0}", "Display: {0}", QualityTitle(_quality)) };

    private void ShowSoundLabel()
    {
        _sound.Content = new IconLabel { Icon = "bell", Text = _soundOn ? T("Ton an", "Sound on") : T("Ton aus", "Sound off") };
        ToolTip.SetTip(_sound, _soundOn ? T("Ton ausschalten", "Turn sound off") : T("Ton einschalten", "Turn sound on"));
    }

    private Control BuildDisplayPanel()
    {
        AutomationProperties.SetName(_sizeChoice, T("Größe", "Size"));
        AutomationProperties.SetName(_fixedChoice, T("Feste Auflösung", "Fixed resolution"));
        _sizeChoice.SelectionChanged += (_, _) => ChooseSize();
        _reconnectNow.IsVisible = false;
        _reconnectNow.Click += (_, _) =>
        {
            _reconnectNow.IsVisible = false;
            _qualityNote.Hide();
            _display.Flyout?.Hide();
            Start();
        };
        _fixedChoice.SelectionChanged += (_, _) => ChooseSize();

        var cards = new UniformGrid { Columns = 2, ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var (name, title, hint) in Qualities)
        {
            var card = new QualityCard(name switch { "fast" => "rocket", UltraLow.Name => "zoom-out", "low" => "download", "medium" => "progress-play", _ => "play" }, title, hint);
            card.Click += (_, _) => ChooseQuality(name);
            _qualityCards.Add(card);
            cards.Children.Add(card);
        }

        AutomationProperties.SetName(_soundSwitch, T("Ton übertragen", "Transfer sound"));
        _soundSwitch.IsCheckedChanged += (_, _) =>
        {
            if (!_choosing)
            {
                SetSound(_soundSwitch.IsChecked == true);
            }
        };

        var done = Ui.Button("check", T("Fertig", "Done"), "MatButton.Primary");
        done.Click += (_, _) => _display.Flyout?.Hide();
        // An agent shows its computer in the size it has.
        var size = new StackPanel
        {
            Spacing = 10,
            IsVisible = !IsAgent,
            Children = { Section(T("Größe", "Size")), new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Children = { _sizeChoice, _fixedChoice } } },
        };
        var keep = Ui.Colored(IsAgent ? T("Gilt sofort, bis zum Trennen.", "Applies at once, until you disconnect.") : T("Gilt sofort und bleibt für diese Verbindung.", "Applies at once and stays with this connection."), "Mat.TextMuted", 11.5);
        keep.TextWrapping = TextWrapping.Wrap;
        return new StackPanel
        {
            Spacing = 10,
            Width = 380,
            Children =
            {
                Ui.Text(T("Anzeige", "Display"), null, 15, FontWeight.SemiBold),
                size,
                Section(T("Bildqualität", "Picture quality")),
                cards,
                _qualityNote,
                _reconnectNow,
                Section(T("Ton", "Sound")),
                new DockPanel { Children = { Ui.Docked(_soundSwitch, Dock.Right), Ui.Text(T("Ton des Remote-Desktops hier abspielen", "Play the sound of the remote desktop here")) } },
                keep,
                new StackPanel { Orientation = Orientation.Horizontal, Children = { done } },
            },
        };
    }

    /// <summary>
    /// A choice of picture quality as a card: quiet with a thin line when not chosen; chosen, the accent's soft colour with an accent line and
    /// the title in the accent's text colour - the hint stays readable on both (no white on accent).
    /// </summary>
    private sealed class QualityCard : Button
    {
        private readonly Border _frame = new() { Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5) };
        private readonly IconLabel _title;
        private readonly TextBlock _hint;
        private bool _selected;

        public QualityCard(string icon, string title, string hint)
        {
            this.Themed("MatButton.Ghost");
            Padding = new Thickness(0);
            CornerRadius = new CornerRadius(10);
            HorizontalAlignment = HorizontalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _title = new IconLabel { Icon = icon, Text = title };
            _hint = Ui.Colored(hint, "Mat.TextMuted", 12);
            _frame.Child = new StackPanel { Spacing = 3, Children = { _title, _hint } };
            Content = _frame;
            AutomationProperties.SetName(this, title);
            Paint();
        }

        public bool IsSelected
        {
            get => _selected;
            set
            {
                _selected = value;
                Paint();
            }
        }

        private void Paint()
        {
            _frame.Use(Border.BackgroundProperty, _selected ? "Mat.AccentSoft" : "Mat.Surface");
            _frame.Use(Border.BorderBrushProperty, _selected ? "Mat.Accent" : "Mat.Border");
            _title.Use(TemplatedControl.ForegroundProperty, _selected ? "Mat.AccentText" : "Mat.Text");
        }
    }

    private static TextBlock Section(string text) => Ui.Colored(text, "Mat.TextMuted", 12, FontWeight.SemiBold);

    /// <summary>The panel shows what the session runs with.</summary>
    private void ShowDisplayChoice()
    {
        _choosing = true;
        try
        {
            _sizeChoice.SelectedIndex = _resolution switch { "auto" => 0, "native" => 1, _ => 2 };
            _fixedChoice.IsVisible = _sizeChoice.SelectedIndex == 2;
            _fixedChoice.SelectedIndex = Math.Max(0, Array.IndexOf(FixedSizes, _resolution));
            for (var index = 0; index < Qualities.Length; index++)
            {
                _qualityCards[index].IsSelected = Qualities[index].Name == _quality;
                // Only Matgate makes the picture smaller before it is sent.
                _qualityCards[index].IsVisible = Qualities[index].Name != UltraLow.Name || UltraLow.IsOffered(_connection);
            }

            _soundSwitch.IsChecked = _soundOn;
            _soundSwitch.IsEnabled = HasSound;
        }
        finally
        {
            _choosing = false;
        }
    }

    private void ChooseSize()
    {
        if (_choosing)
        {
            return;
        }

        _fixedChoice.IsVisible = _sizeChoice.SelectedIndex == 2;
        var resolution = _sizeChoice.SelectedIndex switch
        {
            0 => "auto",
            1 => "native",
            _ => FixedSizes[Math.Max(0, _fixedChoice.SelectedIndex)],
        };
        if (resolution == _resolution)
        {
            return;
        }

        _resolution = resolution;
        Keep(connection => connection with { Resolution = resolution });
        if (!_isConnected || _backend is not { } backend)
        {
            return;
        }

        // The desktop follows at once: the window's size, or the fixed one; "as on the server" keeps what it has now.
        if (resolution == "auto")
        {
            backend.Resize(_wantedWidth, _wantedHeight);
        }
        else if (resolution.Split('x') is [var w, var h] && int.TryParse(w, out var width) && int.TryParse(h, out var height))
        {
            backend.Resize(width, height);
        }
    }

    private void ChooseQuality(string quality)
    {
        foreach (var (card, index) in _qualityCards.Select((card, index) => (card, index)))
        {
            card.IsSelected = Qualities[index].Name == quality;
        }

        if (quality == _quality)
        {
            return;
        }

        var colours = (quality == "fast") != (_quality == "fast");
        _quality = quality;
        UltraLow.Choose(_connection.Id, quality == UltraLow.Name);
        if (quality != UltraLow.Name)
        {
            Keep(connection => connection with { Quality = QualityOf(quality) });
        }

        ShowDisplayLabel();
        _qualityNote.Hide();
        _reconnectNow.IsVisible = false;
        if (_backend is MatgateScreen matgate)
        {
            // Matgate changes its encoder at once.
            matgate.Quality(quality);
            return;
        }

        if (_isConnected && colours)
        {
            // A direct session gets its picture as the server draws it: the colours (and the looks the server spends on) change only
            // with a new connection.
            _qualityNote.Show(T("Die Farben ändern sich beim nächsten Verbinden.", "The colors change with the next connect."), InfoSeverity.Info);
            _reconnectNow.IsVisible = true;
        }
        else if (_isConnected)
        {
            _qualityNote.Show(T("Direkt verbunden kommt das Bild so, wie der Server es zeichnet: weniger Daten spart vor allem „Schnellste Reaktion“ (weniger Farben, ohne Hintergrund).", "Connected directly, the picture comes as the server draws it: “Fastest response” saves the most data (fewer colors, no background)."), InfoSeverity.Info);
        }
    }

    private void SetSound(bool on)
    {
        _soundOn = on && HasSound;
        _choosing = true;
        _sound.IsChecked = _soundOn;
        _soundSwitch.IsChecked = _soundOn;
        _choosing = false;
        ShowSoundLabel();
        _backend?.SoundEnabled(_soundOn);
        if (!_soundOn)
        {
            _audio.Stop();
        }

        Keep(connection => connection with { PlaySound = _soundOn });
    }

    /// <summary>A choice made in the session stays with the connection (when the configuration may be changed).</summary>
    private void Keep(Func<RemoteConnection, RemoteConnection> change)
    {
        if (IsAgent)
        {
            _connection = change(_connection); // an agent is in its server's library only
            return;
        }

        try
        {
            var current = LibraryService.FindConnection(_connection.Id) ?? _connection;
            _connection = LibraryService.SaveConnection(change(current));
        }
        catch (BusinessException exception)
        {
            _connection = change(_connection);
            Log.Info($"Session {_connection.Id}: the choice is not kept ({exception.Message}).");
        }
    }

    private void PlayAudio(ReadOnlySpan<byte> pcm, int rate, int channels)
    {
        if (_soundOn)
        {
            _audio.Play(pcm, rate, channels);
        }
    }

}
