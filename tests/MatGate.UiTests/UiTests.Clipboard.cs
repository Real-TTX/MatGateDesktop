using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Matgate.Display;
using MatGate.Core.Business;
using MatGate.Core.Models;
using MatGate.Core.Platform;
using MatGate.Sessions;

namespace MatGate.UiTests;

/// <summary>
/// The clipboard of a remote desktop against a stand-in for the engine (no Docker): a copy reaches the session without a focus change,
/// what the session did not take goes again, text wins over the picture next to it, a Mac's Cmd is Ctrl in a Windows session; the terminal
/// copies and pastes as Windows Terminal; the website tab's Edit keys on a Mac.
/// </summary>
public sealed partial class UiTests
{
    [AvaloniaFact]
    public void A_copy_reaches_the_session_at_once_without_a_focus_change()
    {
        using var clip = new ClipboardSession();
        var (window, view, screen) = clip.Open();

        // Copied in another program while the session keeps the keyboard: only the clipboard's change number moves.
        SetText(window, "aus Excel");
        clip.Copied();
        Until(window, () => screen.Texts().Contains("aus Excel"));
        Assert.Equal("Text in der Zwischenablage der Sitzung", view.ClipboardNote);
        Assert.False(screen.LastPaste);

        // Nothing new: nothing goes again, also not on the next change number (this computer wrote the clipboard itself, say).
        var sent = screen.Texts().Count;
        clip.Copied();
        Settle(window);
        _ = view.SyncClipboardAsync();
        Settle(window);
        Assert.Equal(sent, screen.Texts().Count);
        window.Close();
    }

    [AvaloniaFact]
    public void What_the_session_did_not_take_goes_again()
    {
        using var clip = new ClipboardSession();
        var (window, view, screen) = clip.Open();

        // The session says no ("clipfailed", as the engine says it when the server refused the list): nothing counts as agreed.
        screen.Answer = FakeScreen.Answers.Failed;
        SetText(window, "Rechnung 4711");
        clip.Copied();
        Until(window, () => screen.Texts().Count == 1);
        Until(window, () => view.ClipboardNote == "Die Zwischenablage kam nicht in der Sitzung an.");

        // The next sync - the focus, a change, a paste - sends it again; taken, it stays agreed.
        screen.Answer = FakeScreen.Answers.Taken;
        _ = view.SyncClipboardAsync();
        Until(window, () => screen.Texts().Count == 2);
        _ = view.SyncClipboardAsync();
        Settle(window);
        Assert.Equal(["Rechnung 4711", "Rechnung 4711"], screen.Texts());

        // Sent and not answered yet, then Ctrl+V (right after Alt+Tab): it goes again with "paste", so the session pastes it and not what
        // it had; the key itself does not go (the engine presses Ctrl+V there once the session has it).
        screen.Answer = FakeScreen.Answers.None;
        SetText(window, "unterwegs");
        clip.Copied();
        Until(window, () => screen.Texts().Count == 3);
        screen.Answer = FakeScreen.Answers.Taken;
        window.KeyPressQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Until(window, () => screen.Texts().Count == 4);
        Assert.Equal("unterwegs", screen.Texts()[^1]);
        Assert.True(screen.LastPaste);
        Settle(window);
        Assert.DoesNotContain(screen.Keys(), key => key.Scancode == 0x2F && key.Down);

        // Taken now: Ctrl+V once more is the key itself (and Ctrl went down again after the engine's paste).
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Control);
        Until(window, () => screen.Keys().Any(key => key.Scancode == 0x2F && key.Down));
        Assert.Equal(4, screen.Texts().Count);
        window.KeyReleaseQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        window.Close();
    }

    [AvaloniaFact]
    public void Text_wins_over_the_picture_next_to_it_and_a_picture_alone_goes_in_pieces()
    {
        using var clip = new ClipboardSession();
        var (window, view, screen) = clip.Open();

        // Excel, Word and Outlook put a picture of the copied text next to it: the text is what was meant. The pictures are made anew
        // on every read, as Windows and macOS decode them: the headless clipboard would hand out its own one, which the session view
        // disposes after reading.
        var item = new DataTransferItem();
        item.SetText("=SUMME(A1:A3)");
        item.Set(DataFormat.Bitmap, () => Picture(16, 8));
        var both = new DataTransfer();
        both.Add(item);
        Run(window, window.Clipboard!.SetDataAsync(both));
        clip.Copied();
        Until(window, () => screen.Texts().Contains("=SUMME(A1:A3)"));
        Assert.DoesNotContain(screen.Ops(), op => op == "screen.clip.begin");

        // A picture alone: begin, the bitmap in pieces no larger than Matgate takes, end.
        var alone = new DataTransferItem();
        alone.Set(DataFormat.Bitmap, () => Picture(300, 300));
        var picture = new DataTransfer();
        picture.Add(alone);
        Run(window, window.Clipboard!.SetDataAsync(picture));
        clip.Copied();
        Until(window, () => screen.Ops().Contains("screen.clip.end"));
        var chunks = screen.Clips.Where(clip => clip.Op == "screen.clip.chunk").ToList();
        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, chunk => Assert.True(chunk.Payload.Length <= 256 * 1024));
        Assert.Equal(40 + (300 * 300 * 4), chunks.Sum(chunk => chunk.Payload.Length));
        Assert.Equal("Bild in der Zwischenablage der Sitzung", view.ClipboardNote);
        Run(window, window.Clipboard!.ClearAsync());
        window.Close();
    }

    [AvaloniaFact]
    public void A_copy_from_the_session_lands_here_and_does_not_go_back()
    {
        using var clip = new ClipboardSession();
        var (window, view, screen) = clip.Open();

        screen.Host!.Event("screen.clip", new JsonObject { ["kind"] = "text" }, Encoding.UTF8.GetBytes("von dort"));
        Until(window, () => view.ClipboardNote == "Text aus der Sitzung in der Zwischenablage");
        Assert.Equal("von dort", Run(window, window.Clipboard!.TryGetTextAsync()));

        // The clipboard changed here because the session's copy was written: it does not go back.
        clip.Copied();
        Settle(window);
        _ = view.SyncClipboardAsync();
        Settle(window);
        Assert.Empty(screen.Texts());
        window.Close();
    }

    [AvaloniaFact]
    public void On_a_Mac_Cmd_C_and_Cmd_V_are_Ctrl_in_a_Windows_session_and_Cmd_alone_the_Windows_key()
    {
        using var clip = new ClipboardSession(mac: true);
        var (window, _, screen) = clip.Open();

        // Cmd+C: Ctrl+C there, no Windows key (Win+C would open something else).
        window.KeyPressQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Meta);
        window.KeyReleaseQwerty(PhysicalKey.C, RawInputModifiers.Meta);
        window.KeyReleaseQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        Settle(window);
        Assert.Equal([(0x1D, true), (0x2E, true), (0x2E, false), (0x1D, false)], screen.Keys());

        // Cmd+V with a new copy: the clipboard goes with "paste" (the engine presses Ctrl+V there), no key, and no Start menu on letting Cmd go.
        screen.Inputs.Clear();
        SetText(window, "vom Mac");
        window.KeyPressQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Meta);
        Until(window, () => screen.Texts().Contains("vom Mac"));
        window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.Meta);
        window.KeyReleaseQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        Settle(window);
        Assert.True(screen.LastPaste);
        Assert.DoesNotContain(screen.Keys(), key => key.Scancode is 0x5B or 0x2F);

        // Cmd alone is a tap of the Windows key; Cmd+E is Win+E.
        screen.Inputs.Clear();
        window.KeyPressQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.Meta);
        window.KeyReleaseQwerty(PhysicalKey.E, RawInputModifiers.Meta);
        window.KeyReleaseQwerty(PhysicalKey.MetaLeft, RawInputModifiers.None);
        Settle(window);
        Assert.Equal([(0x5B, true), (0x5B, false), (0x5B, true), (0x12, true), (0x12, false), (0x5B, false)], screen.Keys());
        window.Close();
    }

    [AvaloniaFact]
    public void The_command_keys_of_a_Mac_keep_Shift_and_Ctrl_and_let_go_of_everything()
    {
        var keys = new CommandKeys();

        // Cmd+Shift+Z: Shift goes as it is, Z as Ctrl+Z - together Ctrl+Shift+Z (redo).
        Assert.Empty(keys.Translate(PhysicalKey.MetaLeft, true, KeyModifiers.None));
        Assert.Equal([(PhysicalKey.ShiftLeft, true)], keys.Translate(PhysicalKey.ShiftLeft, true, KeyModifiers.Meta));
        Assert.Equal([(PhysicalKey.ControlLeft, true), (PhysicalKey.Z, true)], keys.Translate(PhysicalKey.Z, true, KeyModifiers.Meta | KeyModifiers.Shift));
        Assert.Equal([(PhysicalKey.Z, true)], keys.Translate(PhysicalKey.Z, true, KeyModifiers.Meta | KeyModifiers.Shift)); // repeated
        Assert.Equal([(PhysicalKey.Z, false), (PhysicalKey.ControlLeft, false)], keys.Translate(PhysicalKey.Z, false, KeyModifiers.Meta | KeyModifiers.Shift));
        Assert.Empty(keys.Translate(PhysicalKey.MetaLeft, false, KeyModifiers.Shift));

        // Cmd+Ctrl+C is no shortcut of the Mac's: the Windows key after all.
        Assert.Empty(keys.Translate(PhysicalKey.MetaLeft, true, KeyModifiers.None));
        Assert.Equal([(PhysicalKey.MetaLeft, true), (PhysicalKey.ControlLeft, true)], keys.Translate(PhysicalKey.ControlLeft, true, KeyModifiers.Meta));
        Assert.False(keys.IsShortcut(PhysicalKey.C, KeyModifiers.Meta | KeyModifiers.Control));

        // The focus went elsewhere: nothing is held any more, a new Cmd starts over.
        keys.Reset();
        Assert.Empty(keys.Translate(PhysicalKey.MetaLeft, true, KeyModifiers.None));
        Assert.True(keys.IsShortcut(PhysicalKey.V, KeyModifiers.Meta));
        keys.Consume();
        Assert.Empty(keys.Translate(PhysicalKey.MetaLeft, false, KeyModifiers.None));
    }

    [AvaloniaFact]
    public void The_terminal_copies_and_pastes_as_Windows_Terminal()
    {
        TerminalView.MacKeysForTests = false;
        var terminal = new TerminalView();
        var sent = new StringBuilder();
        terminal.Input += bytes => sent.Append(Encoding.UTF8.GetString(bytes));
        var window = new Window { Width = 800, Height = 500, Content = terminal };
        try
        {
            window.Show();
            terminal.Focus();
            terminal.Buffer.Feed("demo@server:~$ ls");
            Settle(window);

            // Ctrl+C with a selection copies it (and lets it go); without one it stops the program.
            terminal.SelectAll();
            window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
            Settle(window);
            Assert.StartsWith("demo@server:~$ ls", Run(window, window.Clipboard!.TryGetTextAsync()));
            Assert.False(terminal.HasSelection);
            Assert.Equal("", sent.ToString());
            window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
            Settle(window);
            Assert.Equal("\x03", sent.ToString());

            // Ctrl+V pastes (Ctrl+Shift+V and Shift+Insert as before); line ends become Enter.
            sent.Clear();
            SetText(window, "echo eins\necho zwei");
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
            Settle(window);
            Assert.Equal("echo eins\recho zwei", sent.ToString());
            Assert.Equal("", terminal.ClipboardProblem);
        }
        finally
        {
            TerminalView.MacKeysForTests = null;
            window.Close();
        }
    }

    [Theory]
    [InlineData(1UL << 20, "c", "copy:")]
    [InlineData(1UL << 20, "v", "paste:")]
    [InlineData(1UL << 20, "x", "cut:")]
    [InlineData(1UL << 20, "a", "selectAll:")]
    [InlineData(1UL << 20, "z", "undo:")]
    [InlineData((1UL << 20) | (1UL << 17), "Z", "redo:")]
    [InlineData((1UL << 20) | (1UL << 17), "C", null)]
    [InlineData((1UL << 20) | (1UL << 18), "c", null)]
    [InlineData((1UL << 20) | (1UL << 19), "v", null)]
    [InlineData(1UL << 18, "c", null)]
    [InlineData(1UL << 20, "q", null)]
    public void The_website_tab_on_a_Mac_does_the_Edit_menu_s_part_for_its_keys(ulong flags, string characters, string? action) =>
        Assert.Equal(action, WebKitBrowser.EditAction(flags, characters));

    // ---------------------------------------------------------------- helpers

    private static void SetText(Window window, string text) => Run(window, window.Clipboard!.SetTextAsync(text));

    private static void Run(Window window, Task task)
    {
        for (var until = DateTime.UtcNow.AddSeconds(5); !task.IsCompleted && DateTime.UtcNow < until;)
        {
            Settle(window);
        }

        task.GetAwaiter().GetResult();
    }

    private static T Run<T>(Window window, Task<T> task)
    {
        Run(window, (Task)task);
        return task.Result;
    }

    private static void Until(Window window, Func<bool> condition)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); !condition() && DateTime.UtcNow < until;)
        {
            Settle(window);
        }

        Assert.True(condition());
    }

    private static Bitmap Picture(int width, int height)
    {
        var picture = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var pixels = picture.Lock())
        {
            var row = new byte[width * 4];
            Array.Fill(row, (byte)0x7F);
            for (var line = 0; line < height; line++)
            {
                System.Runtime.InteropServices.Marshal.Copy(row, 0, pixels.Address + line * pixels.RowBytes, row.Length);
            }
        }

        return picture;
    }

    /// <summary>A session window against <see cref="FakeScreen"/>, with a clipboard change number the test moves.</summary>
    private sealed class ClipboardSession : IDisposable
    {
        private readonly TestData _data = new();
        private long _sequence = 1;
        private SessionView? _view;

        public ClipboardSession(bool mac = false)
        {
            SettingsService.Update(settings => settings with { ConfirmCloseSession = false });
            ClipboardChanges.SequenceForTests = () => Interlocked.Read(ref _sequence);
            SessionView.ClipAnswerWait = TimeSpan.FromSeconds(30);
            SessionView.CommandKeysForTests = mac;
            SessionView.BackendForTests = (_, host) => Screen = new FakeScreen { Host = host };
        }

        public FakeScreen? Screen { get; private set; }

        public (SessionWindow Window, SessionView View, FakeScreen Screen) Open()
        {
            var credential = CredentialService.Save(new StoredCredential { Name = "Test", UserName = "demo" }, "demo-only-pw");
            var window = SessionWindow.Show(new RemoteConnection { Name = "Terminalserver", Protocol = ConnectionProtocol.Rdp, Host = "127.0.0.1", Port = 1, CredentialId = credential.Id });
            Until(window, () => window.View.IsConnected);
            Settle(window);
            _view = window.View;
            Assert.True(_view.WatchesClipboard);

            // The headless clipboard is one for all tests: empty, without a change number, so nothing of an earlier test goes there.
            Run(window, window.Clipboard!.ClearAsync());
            Settle(window);
            Screen!.Clips.Clear();
            return (window, window.View, Screen);
        }

        /// <summary>
        /// Something was copied: the clipboard's change number moves, as the system's does, and the watch looks (its timer's tick - the
        /// headless dispatcher runs no timers).
        /// </summary>
        public void Copied()
        {
            Interlocked.Increment(ref _sequence);
            _view?.WatchClipboard();
        }

        public void Dispose()
        {
            SessionView.BackendForTests = null;
            SessionView.CommandKeysForTests = null;
            SessionView.ClipAnswerWait = TimeSpan.FromSeconds(3);
            ClipboardChanges.SequenceForTests = null;
            _data.Dispose();
        }
    }

    /// <summary>The engine as the session view sees it: records what goes there and answers the clipboard as the engine does.</summary>
    private sealed class FakeScreen : IScreenBackend
    {
        public enum Answers
        {
            Taken,
            Failed,
            None,
        }

        private bool _paste;

        public IScreenHost? Host { get; set; }

        public Answers Answer { get; set; } = Answers.Taken;

        public ConcurrentQueue<(string Op, JsonObject Data, byte[] Payload)> Clips { get; } = new();

        public ConcurrentQueue<JsonObject> Inputs { get; } = new();

        public bool LastPaste => _paste;

        public string Name => "Stand-in";

        public bool ClipImages => true;

        public bool ClipFiles => false;

        public bool Sound => false;

        public int ColorDepth => 32;

        public bool QualityColours => false;

        public List<string> Texts() => Clips.Where(clip => clip.Op == "screen.clip.set").Select(clip => Encoding.UTF8.GetString(clip.Payload)).ToList();

        public List<string> Ops() => Clips.Select(clip => clip.Op).ToList();

        public List<(int Scancode, bool Down)> Keys() => Inputs
            .Where(input => input["t"]?.GetValue<string>() == "k")
            .Select(input => ((int)input["s"]!.GetValue<double>(), input["d"]!.GetValue<double>() == 1))
            .ToList();

        public Task ConnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<string?> RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            return null;
        }

        public bool WithFrame(FrameReader reader) => false;

        public void Input(JsonObject data) => Inputs.Enqueue(data);

        public void Resize(int width, int height)
        {
        }

        public void Clip(string op, JsonObject data, ReadOnlyMemory<byte> payload)
        {
            Clips.Enqueue((op, data, payload.ToArray()));
            if (op is "screen.clip.set" or "screen.clip.begin")
            {
                _paste = data["paste"]?.GetValue<bool>() == true;
            }

            if (op is not ("screen.clip.set" or "screen.clip.end"))
            {
                return;
            }

            // The engine answers once the remote desktop took the list (RDP) - here at once.
            switch (Answer)
            {
                case Answers.Taken:
                    Host!.Event("screen.clip.done", new JsonObject { ["paste"] = _paste });
                    break;
                case Answers.Failed:
                    Host!.Status("clipfailed");
                    break;
            }
        }

        public Task<ClipPiece> ClipReadAsync(string token, int index, long offset, CancellationToken cancellationToken) =>
            Task.FromException<ClipPiece>(new ScreenException("Nothing on the remote clipboard."));

        public void SecureAttention()
        {
        }

        public void SoundEnabled(bool on)
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
