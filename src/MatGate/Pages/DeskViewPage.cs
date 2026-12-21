using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mat.Remote.Contracts.Desk;
using MatDesktop;
using MatGate.Controls;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Sessions;

namespace MatGate.Pages;

/// <summary>
/// A page of a desk server, opened from its node in the menu (<see cref="DeskView"/>): "Neue Verbindung" (a Desk-ID typed in: Verbinden, or into the library),
/// "Warteschlange" (the computers waiting for a supporter - read again every 15 seconds while shown: Verbinden, Ansehen where the host can be watched only),
/// "Meine Computer" (installed devices and saved computers: Verbinden, Ansehen, In die Bibliothek) and "Einladungen" (a new QuickDesk invitation; the list and
/// "Zurücknehmen" where the server has them). What it does is <see cref="ServerSources"/>'; a session opens like any connection (<see cref="SessionLauncher"/>).
/// </summary>
public sealed class DeskViewPage : UserControl
{
    private readonly TextBlock _title = new TextBlock().Themed("MatText.PageTitle");
    private readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 18) };
    private readonly InfoBar _message = new();
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };

    // Neue Verbindung
    private readonly FormFields _fields = new();
    private readonly TextBox _deskId = new() { Watermark = "123 456 789", MinWidth = 320 };
    private readonly TextBox _name = new() { Watermark = T("Leer: die Desk-ID", "Empty: the Desk ID"), MinWidth = 320 };
    private readonly ComboBox _mode = new() { ItemsSource = new[] { T("Steuern", "Control"), T("Nur ansehen", "View only") }, SelectedIndex = 0, MinWidth = 320 };
    private readonly MatFormField _modeField;
    private readonly Button _connectId = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _saveId = Ui.Button("save", T("In die Bibliothek", "Into the library"));
    private readonly ScrollViewer _newConnection = new();

    // Warteschlange
    private readonly DataTable<DeskSessionEntry> _queue = new(T("Warteschlange", "Waiting queue")) { MinHeight = 240 };
    private readonly Button _queueConnect = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _queueView = Ui.Button("eye", T("Ansehen", "View"));
    private readonly Button _queueRefresh = Ui.Button("refresh", T("Aktualisieren", "Refresh"));
    private readonly TextBlock _queueState = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly Control _queuePanel;

    // Meine Computer
    private readonly DataTable<DeskComputer> _computers = new(T("Meine Computer", "My computers")) { MinHeight = 240 };
    private readonly Button _computerConnect = Ui.Button("play", T("Verbinden", "Connect"), "MatButton.Primary");
    private readonly Button _computerView = Ui.Button("eye", T("Ansehen", "View"));
    private readonly Button _computerSave = Ui.Button("save", T("In die Bibliothek", "Into the library"));
    private readonly Button _computerRefresh = Ui.Button("refresh", T("Aktualisieren", "Refresh"));
    private readonly Control _computersPanel;

    // Einladungen
    private readonly TextBox _note = new() { Watermark = T("Notiz für dich (z. B. Frau Müller, Drucker)", "A note for you (e.g. Ms Miller, printer)"), MinWidth = 320 };
    private readonly Button _invite = Ui.Button("plus", T("Einladung erstellen", "Create invitation"), "MatButton.Primary");
    private readonly DataTable<InviteResponse> _invites = new(T("Einladungen", "Invitations")) { MinHeight = 200 };
    private readonly Button _copyCode = Ui.Button("copy", T("Code kopieren", "Copy code"));
    private readonly Button _copyLink = Ui.Button("link", T("Download-Link kopieren", "Copy download link"));
    private readonly Button _revoke = Ui.Button("trash", T("Zurücknehmen", "Take back"), "MatButton.Danger");
    private readonly Button _invitesRefresh = Ui.Button("refresh", T("Aktualisieren", "Refresh"));
    private readonly TextBlock _invitesNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Control _invitesPanel;

    private ServerSource? _source;

    public DeskViewPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _intro.Themed("MatText.Muted");
        _queueState.Themed("MatText.Muted");
        _invitesNote.Themed("MatText.Muted");
        AutomationProperties.SetName(_deskId, "Desk-ID");
        AutomationProperties.SetName(_name, "Name");
        AutomationProperties.SetName(_mode, T("Modus", "Mode"));
        AutomationProperties.SetName(_note, T("Notiz", "Note"));

        // Neue Verbindung: Desk-ID, name, mode, then Verbinden / In die Bibliothek.
        _modeField = _fields.Add("Mode", T("Modus", "Mode"), _mode, T("„Nur ansehen“: nichts von hier erreicht den anderen PC; Steuerung lässt sich in der Sitzung anfordern.", "“View only”: nothing from here reaches the other PC; control can be requested in the session."));
        _newConnection.Content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Ui.Card(new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        _fields.Add("DeskId", "Desk-ID", _deskId, T("Die neun Ziffern, die der andere PC zeigt (QuickDesk, „Diesen PC freigeben“). Der andere PC wird immer gefragt.", "The nine digits the other PC shows (QuickDesk, “Share this PC”). The other PC is always asked.")),
                        _fields.Add(nameof(RemoteConnection.Name), "Name", _name),
                        _modeField,
                    },
                }),
                new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _connectId, _saveId } },
            },
        };
        _connectId.Click += async (_, _) => await ConnectTypedAsync();
        _saveId.Click += (_, _) => SaveTyped();
        _deskId.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                await ConnectTypedAsync();
            }
        };

        // Warteschlange
        _queue
            .AddColumn("Name", "2*", entry => DataTable<DeskSessionEntry>.TextCell(entry.Name, isStrong: true))
            .AddColumn("Desk-ID", "130", entry => DataTable<DeskSessionEntry>.TextCell(DeskApi.FormatId(entry.DeskId)))
            .AddColumn(T("System", "System"), "1*", entry => DataTable<DeskSessionEntry>.TextCell(entry.Os.Length > 0 ? entry.Os : "–", "Mat.TextMuted"))
            .AddColumn(T("Wartet seit", "Waiting since"), "1.2*", entry => DataTable<DeskSessionEntry>.TextCell(Formats.When(entry.Since), "Mat.TextMuted"))
            .AddColumn(T("Status", "Status"), "1.5*", entry => DataTable<DeskSessionEntry>.TextCell(QueueState(entry), entry.Busy || entry.TakenBy is not null ? "Mat.TextMuted" : null));
        _queue.EmptyText = T("Niemand wartet gerade.", "Nobody is waiting right now.");
        _queue.SelectionChanged += (_, _) => ApplyQueueButtons();
        _queue.ItemActivated += async (_, entry) => await ConnectAsync(entry.DeskId, entry.Name, viewOnly: false);
        var queueActions = new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _queueConnect, _queueView, _queueRefresh } };
        queueActions.ServeAsMenuOf(_queue.List);
        _queuePanel = new DockPanel { Children = { Ui.Docked(_queueState, Dock.Top), Ui.Docked(queueActions, Dock.Bottom), _queue } };
        _queueConnect.Click += async (_, _) =>
        {
            if (_queue.SelectedItem is { } entry)
            {
                await ConnectAsync(entry.DeskId, entry.Name, viewOnly: false);
            }
        };
        _queueView.Click += async (_, _) =>
        {
            if (_queue.SelectedItem is { } entry)
            {
                await ConnectAsync(entry.DeskId, entry.Name, viewOnly: true);
            }
        };
        _queueRefresh.Click += async (_, _) => await RefreshQueueAsync(showErrors: true);
        _timer.Tick += async (_, _) => await RefreshQueueAsync(showErrors: false);

        // Meine Computer
        _computers
            .AddColumn("Name", "2*", computer => DataTable<DeskComputer>.TextCell(computer.Name, isStrong: true))
            .AddColumn("Desk-ID", "130", computer => DataTable<DeskComputer>.TextCell(DeskApi.FormatId(computer.DeskId)))
            .AddColumn(T("Status", "Status"), "110", computer => DataTable<DeskComputer>.TextCell(computer.Online switch
            {
                true => T("online", "online"),
                false => T("offline", "offline"),
                _ => "–",
            }, computer.Online == true ? null : "Mat.TextMuted"))
            .AddColumn(T("Gruppe", "Group"), "1*", computer => DataTable<DeskComputer>.TextCell(computer.Group.Length > 0 ? computer.Group : "–", "Mat.TextMuted"))
            .AddColumn(T("Art", "Kind"), "1.4*", computer => DataTable<DeskComputer>.TextCell(ComputerKind(computer), "Mat.TextMuted"));
        _computers.EmptyText = T("Noch keine Computer – installierte Geräte (Unbeaufsichtigter Zugriff) und gespeicherte Computer des Servers stehen hier.", "No computers yet – installed devices (unattended access) and the server’s saved computers show here.");
        _computers.SelectionChanged += (_, _) => ApplyComputerButtons();
        _computers.ItemActivated += async (_, computer) => await ConnectAsync(computer.DeskId, computer.Name, viewOnly: computer.Mode == DeskModes.View);
        var computerActions = new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _computerConnect, _computerView, _computerSave, _computerRefresh } };
        computerActions.ServeAsMenuOf(_computers.List);
        _computersPanel = new DockPanel { Children = { Ui.Docked(computerActions, Dock.Bottom), _computers } };
        _computerConnect.Click += async (_, _) =>
        {
            if (_computers.SelectedItem is { } computer)
            {
                await ConnectAsync(computer.DeskId, computer.Name, viewOnly: false);
            }
        };
        _computerView.Click += async (_, _) =>
        {
            if (_computers.SelectedItem is { } computer)
            {
                await ConnectAsync(computer.DeskId, computer.Name, viewOnly: true);
            }
        };
        _computerSave.Click += (_, _) =>
        {
            if (_computers.SelectedItem is { } computer)
            {
                Save(computer.DeskId, computer.Name, computer.Mode == DeskModes.View);
            }
        };
        _computerRefresh.Click += async (_, _) => await RefreshComputersAsync();

        // Einladungen
        _invites
            .AddColumn("Code", "110", invite => DataTable<InviteResponse>.TextCell(invite.Code, isStrong: true))
            .AddColumn(T("Notiz", "Note"), "2*", invite => DataTable<InviteResponse>.TextCell(invite.Note ?? "–", invite.Note is null ? "Mat.TextMuted" : null))
            .AddColumn(T("Gültig bis", "Valid until"), "1.3*", invite => DataTable<InviteResponse>.TextCell(Formats.When(invite.Expires), "Mat.TextMuted"))
            .AddColumn(T("Erstellt", "Created"), "1.3*", invite => DataTable<InviteResponse>.TextCell(Formats.When(invite.Created), "Mat.TextMuted"));
        _invites.EmptyText = T("Keine Einladung offen.", "No open invitation.");
        _invites.SelectionChanged += (_, _) => ApplyInviteButtons();
        _invite.Click += async (_, _) => await CreateInviteAsync();
        _copyCode.Click += async (_, _) =>
        {
            if (_invites.SelectedItem is { } invite)
            {
                await CopyAsync(invite.Code, F("Code {0} kopiert.", "Code {0} copied.", invite.Code));
            }
        };
        _copyLink.Click += async (_, _) =>
        {
            if (_invites.SelectedItem is { } invite && _source is { } source && DownloadPath(invite) is { } path)
            {
                await CopyAsync(ServerSources.DownloadAddress(source.Id, path), T("Download-Link kopiert.", "Download link copied."));
            }
        };
        _revoke.Click += async (_, _) => await RevokeAsync();
        _invitesRefresh.Click += async (_, _) => await RefreshInvitesAsync();
        var create = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 14), Children = { _note, _invite } };
        var inviteActions = new ActionBar { Margin = new Thickness(0, 12, 0, 0), Children = { _copyCode, _copyLink, _invitesRefresh, _revoke } };
        ActionBar.SetSeparated(_revoke, true);
        inviteActions.ServeAsMenuOf(_invites.List);
        _invitesPanel = new DockPanel { Children = { Ui.Docked(create, Dock.Top), Ui.Docked(_invitesNote, Dock.Top), Ui.Docked(inviteActions, Dock.Bottom), _invites } };

        var page = new DockPanel { Margin = new Thickness(36, 28, 36, 24) };
        page.Children.Add(Ui.Docked(_title, Dock.Top));
        page.Children.Add(Ui.Docked(_intro, Dock.Top));
        page.Children.Add(Ui.Docked(new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { _message } }, Dock.Top));
        page.Children.Add(_body);
        Content = page;

        Ui.WhileShown(
            this,
            () =>
            {
                SettingsService.Changed += OnSettingsChanged;
                ServerSources.Changed += OnSourcesChanged;
                _timer.Start();
            },
            () =>
            {
                SettingsService.Changed -= OnSettingsChanged;
                ServerSources.Changed -= OnSourcesChanged;
                _timer.Stop();
            },
            () => { });
    }

    /// <summary>The page shown now.</summary>
    public DeskView View { get; private set; }

    /// <summary>The server shown.</summary>
    public ServerSource? Source => _source;

    public string Title => _title.Text ?? "";

    public TextBox DeskIdBox => _deskId;

    public TextBox NameBox => _name;

    public ComboBox ModeChoice => _mode;

    public Button ConnectButton => _connectId;

    public Button SaveButton => _saveId;

    public DataTable<DeskSessionEntry> Queue => _queue;

    public Button QueueViewButton => _queueView;

    public DataTable<DeskComputer> Computers => _computers;

    public DataTable<InviteResponse> Invites => _invites;

    public TextBox NoteBox => _note;

    public Button InviteButton => _invite;

    public Button RevokeButton => _revoke;

    public InfoBar Message => _message;

    public void ShowMessage(string text, InfoSeverity severity) => _message.Show(text, severity);

    /// <summary>Shows a page of a server; reads what it shows from the server (the queue's last answer shows at once).</summary>
    public void Load(Guid sourceId, DeskView view)
    {
        _message.Hide();
        _fields.Clear();
        View = view;
        _source = ServerSources.Find(sourceId);
        var name = _source?.Name ?? "";
        _title.Text = $"{LibraryTreeRow.DeskViewName(view)} · {name}";
        _intro.Text = view switch
        {
            DeskView.NewConnection => F("Verbinde dich über „{0}“ mit einem PC, der dir seine Desk-ID nennt. Der andere PC wird immer gefragt, bevor du etwas siehst. „In die Bibliothek“ legt eine Desk-Verbindung an, die du später wieder öffnest.", "Connect via “{0}” to a PC that tells you its Desk ID. The other PC is always asked before you see anything. “Into the library” creates a desk connection that you can open again later.", name),
            DeskView.Queue => F("Die PCs, die auf „{0}“ auf Hilfe warten (QuickDesk, „Diesen PC freigeben“) und die du sehen darfst. Verbinden fragt den anderen PC; „Ansehen“ nur, wo der PC das kann.", "The PCs waiting for help on “{0}” (QuickDesk, “Share this PC”) that you may see. Connect asks the other PC; “View” only where the PC can do it.", name),
            DeskView.Computers => F("Deine Computer auf „{0}“: installierte Geräte (Unbeaufsichtigter Zugriff) und gespeicherte Computer – dieselbe Liste wie „Meine Computer“ im Browser.", "Your computers on “{0}”: installed devices (unattended access) and saved computers – the same list as “My computers” in the browser.", name),
            _ => F("Eine Einladung ist ein Code für QuickDesk: wer ihn eingibt (oder QuickDesk mit dem Link lädt), landet in deiner Warteschlange auf „{0}“. Sie gilt sieben Tage.", "An invitation is a code for QuickDesk: whoever enters it (or loads QuickDesk with the link) lands in your waiting queue on “{0}”. It is valid for seven days.", name),
        };

        if (_source is not { HasDesk: true })
        {
            _body.Content = new EmptyState("login", T("Nicht angemeldet", "Not signed in"),
                F("Dieser Computer ist bei „{0}“ für die Fernwartung nicht angemeldet. Öffne den Server und melde dich an.", "This computer is not signed in for remote support at “{0}”. Open the server and sign in.", name), SignInButton());
            return;
        }

        switch (view)
        {
            case DeskView.NewConnection:
                _deskId.Text = "";
                _name.Text = "";
                _mode.SelectedIndex = 0;
                _modeField.IsVisible = _source.Desk!.CanViewOnly;
                _saveId.IsEnabled = !AccessPolicy.IsConfigurationLocked;
                _body.Content = _newConnection;
                Ui.Post(() => _deskId.Focus());
                break;
            case DeskView.Queue:
                _body.Content = _queuePanel;
                ShowQueue();
                _ = RefreshQueueAsync(showErrors: true);
                break;
            case DeskView.Computers:
                _computers.SetItems([], computer => computer.DeskId);
                _body.Content = _computersPanel;
                ApplyComputerButtons();
                _ = RefreshComputersAsync();
                break;
            default:
                _note.Text = "";
                _invitesNote.Text = ServerSources.CanListInvites(_source)
                    ? ""
                    : T("Dieser Server zeigt nur die Einladungen, die du hier seit dem Start erstellt hast; zurücknehmen geht erst mit einem neueren Server.", "This server only shows the invitations you created here since the start; taking them back needs a newer server.");
                _invitesNote.IsVisible = _invitesNote.Text.Length > 0;
                _invites.SetItems([], invite => invite.Code);
                _body.Content = _invitesPanel;
                ApplyInviteButtons();
                _ = RefreshInvitesAsync();
                break;
        }
    }

    private Button SignInButton()
    {
        var button = Ui.Button("server", T("Server öffnen", "Open server"), "MatButton.Primary");
        button.Click += (_, _) =>
        {
            if (_source is { } source)
            {
                Ui.MainOf(this)?.ShowServerForm(source.Id);
            }
        };
        return button;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(() =>
    {
        // Signed out meanwhile (here or a 401 of the server): the page says so.
        if (_source is { } shown && ServerSources.Find(shown.Id) is var now && now?.HasDesk != shown.HasDesk)
        {
            Load(shown.Id, View);
        }
    });

    private void OnSourcesChanged(object? sender, EventArgs e) => Ui.Post(() =>
    {
        if (View == DeskView.Queue && _source is not null)
        {
            ShowQueue();
        }
    });

    // ---- Neue Verbindung ----

    private async Task ConnectTypedAsync()
    {
        _fields.Clear();
        if (_source is null)
        {
            return;
        }

        try
        {
            await SessionLauncher.OpenAsync(ServerSources.ConnectionFor(_source.Id, _deskId.Text ?? "", _name.Text, _mode.SelectedIndex == 1), Ui.WindowOf(this));
        }
        catch (BusinessException exception)
        {
            ShowError(exception);
        }
    }

    private void SaveTyped()
    {
        _fields.Clear();
        Save(_deskId.Text ?? "", _name.Text, _mode.SelectedIndex == 1);
    }

    private void Save(string deskId, string? name, bool viewOnly)
    {
        if (_source is null)
        {
            return;
        }

        try
        {
            var parsed = DeskApi.ParseId(deskId);
            if (parsed is not null && ServerSources.Saved(_source.Id, parsed) is { } known)
            {
                _message.Show(F("„{0}“ steht schon in der Bibliothek.", "“{0}” is already in the library.", known.Name), InfoSeverity.Info);
                return;
            }

            var saved = ServerSources.SaveToLibrary(_source.Id, deskId, name, viewOnly);
            _message.Show(F("„{0}“ steht jetzt in der eigenen Bibliothek.", "“{0}” is now in your own library.", saved.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            ShowError(exception);
        }
    }

    private void ShowError(BusinessException exception)
    {
        if (View != DeskView.NewConnection || !_fields.ShowError(exception.Field, exception.Message))
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    // ---- Warteschlange ----

    private void ShowQueue()
    {
        if (_source is null)
        {
            return;
        }

        var queue = ServerSources.Queue(_source.Id);
        _queue.SetItems(queue?.Entries ?? [], entry => entry.DeskId);
        _queueState.Text = queue is null
            ? T("Wird gelesen …", "Reading …")
            : queue.Error is { } error
                ? F("Zuletzt gelesen {0} – {1}", "Last read {0} – {1}", Formats.When(queue.Fetched), error)
                : queue.Count == 1
                    ? F("1 PC wartet · gelesen {0}", "1 PC waiting · read {0}", Formats.When(queue.Fetched))
                    : F("{0} PCs warten · gelesen {1}", "{0} PCs waiting · read {1}", queue.Count, Formats.When(queue.Fetched));
        ApplyQueueButtons();
    }

    private async Task RefreshQueueAsync(bool showErrors)
    {
        if (View != DeskView.Queue || _source is not { HasDesk: true } source || !IsEffectivelyVisible)
        {
            return;
        }

        try
        {
            await ServerSources.RefreshQueueAsync(source.Id);
        }
        catch (BusinessException exception)
        {
            if (showErrors)
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        }

        ShowQueue();
    }

    private void ApplyQueueButtons()
    {
        var entry = _queue.SelectedItem;
        _queueConnect.IsEnabled = entry is not null;
        _queueView.IsVisible = _source?.Desk?.CanViewOnly == true;
        _queueView.IsEnabled = entry is { ViewMode: true };
        ToolTip.SetTip(_queueView, entry is { ViewMode: false } ? T("Dieser PC kann nur gesteuert werden (ein älteres Programm).", "This PC can only be controlled (an older program).") : null);
    }

    private static string QueueState(DeskSessionEntry entry) => entry switch
    {
        { TakenBy: { Length: > 0 } who, ActiveMode: DeskModes.View } => F("{0} sieht zu", "{0} is watching", who),
        { TakenBy: { Length: > 0 } who } => F("bei {0}", "with {0}", who),
        { Busy: true } => T("verbunden", "connected"),
        { Invite: { Length: > 0 } code } => F("wartet (Einladung {0})", "waiting (invitation {0})", code),
        _ => T("wartet", "waiting"),
    };

    // ---- Meine Computer ----

    private async Task RefreshComputersAsync()
    {
        if (_source is not { HasDesk: true } source)
        {
            return;
        }

        try
        {
            _computers.SetItems(await ServerSources.ComputersAsync(source.Id), computer => computer.DeskId);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        ApplyComputerButtons();
    }

    private void ApplyComputerButtons()
    {
        var computer = _computers.SelectedItem;
        _computerConnect.IsEnabled = computer is not null;
        _computerView.IsVisible = _source?.Desk?.CanViewOnly == true;
        _computerView.IsEnabled = computer is not null;
        _computerSave.IsEnabled = computer is not null && !AccessPolicy.IsConfigurationLocked;
    }

    private static string ComputerKind(DeskComputer computer) => (computer.IsDevice, computer.IsSaved) switch
    {
        (true, true) => T("Gerät, gespeichert", "Device, saved"),
        (true, false) => T("Gerät (unbeaufsichtigt)", "Device (unattended)"),
        _ => T("Gespeichert", "Saved"),
    };

    // ---- Einladungen ----

    private async Task CreateInviteAsync()
    {
        if (_source is null)
        {
            return;
        }

        try
        {
            var invite = await ServerSources.CreateInviteAsync(_source.Id, _note.Text);
            _note.Text = "";
            _message.Show(F("Einladung {0} – gültig bis {1}. Die Person gibt den Code in QuickDesk ein oder lädt QuickDesk mit dem Link.", "Invitation {0} – valid until {1}. The person enters the code in QuickDesk or loads QuickDesk with the link.", invite.Code, Formats.When(invite.Expires)), InfoSeverity.Success);
            await RefreshInvitesAsync(select: invite.Code);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task RefreshInvitesAsync(string? select = null)
    {
        if (_source is not { HasDesk: true } source)
        {
            return;
        }

        try
        {
            var invites = await ServerSources.InvitesAsync(source.Id);
            _invites.SetItems(invites, invite => invite.Code);
            if (select is not null && invites.FirstOrDefault(invite => invite.Code == select) is { } chosen)
            {
                _invites.SelectedItem = chosen;
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        ApplyInviteButtons();
    }

    private async Task RevokeAsync()
    {
        if (_source is null || _invites.SelectedItem is not { } invite)
        {
            return;
        }

        if (!await Dialogs.ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Einladung zurücknehmen?", "Take invitation back?"),
                F("Der Code {0} gilt danach nicht mehr. Wer schon damit wartet, bleibt in der Warteschlange.", "The code {0} is no longer valid afterwards. Whoever is already waiting with it stays in the queue.", invite.Code),
                T("Zurücknehmen", "Take back"), isDestructive: true))
        {
            return;
        }

        try
        {
            await ServerSources.DeleteInviteAsync(_source.Id, invite.Code);
            _message.Show(F("Einladung {0} zurückgenommen.", "Invitation {0} taken back.", invite.Code), InfoSeverity.Success);
            await RefreshInvitesAsync();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void ApplyInviteButtons()
    {
        var invite = _invites.SelectedItem;
        var allowed = !AccessPolicy.IsMatgateDisabled;
        _invite.IsEnabled = allowed;
        _copyCode.IsEnabled = invite is not null;
        _copyLink.IsEnabled = invite is not null && DownloadPath(invite) is not null;
        _revoke.IsVisible = _source is not null && ServerSources.CanListInvites(_source);
        _revoke.IsEnabled = invite is not null;
    }

    // The download for this system (else the first one the server offers).
    private static string? DownloadPath(InviteResponse invite)
    {
        var system = OperatingSystem.IsMacOS() ? "macos" : "windows";
        return invite.Downloads.TryGetValue(system, out var path) ? path : invite.Downloads.Values.FirstOrDefault();
    }

    private async Task CopyAsync(string text, string done)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            _message.Show(done, InfoSeverity.Success);
        }
    }

    // ---- sessions ----

    private async Task ConnectAsync(string deskId, string name, bool viewOnly)
    {
        if (_source is null)
        {
            return;
        }

        try
        {
            await SessionLauncher.OpenAsync(ServerSources.ConnectionFor(_source.Id, deskId, name, viewOnly), Ui.WindowOf(this));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
