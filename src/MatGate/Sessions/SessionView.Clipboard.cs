using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Matgate.Display;
using MatGate.Core.Business;
using MatGate.Core.Infrastructure;
using MatGate.Core.Platform;

namespace MatGate.Sessions;

/// <summary>
/// The clipboard between this computer and a remote desktop, both ways, as Remote Desktop's own client has it: text, pictures and files
/// (RDP; VNC only text; a session on Matgate text and pictures). What is copied on the remote desktop lands on this computer's clipboard
/// at once - files are fetched into a folder of MatGate's first. What is copied here goes to the session as soon as it is copied (the
/// clipboard's change number, <see cref="ClipboardChanges"/>), and again whenever the session gets the focus; Ctrl+V (Cmd+V on a Mac) and
/// Shift+Insert send it first and paste once the session has it. Files go by their path: nothing is copied before the remote side reads it.
/// What went there counts only once the session answered (screen.clip.done): a send that failed ("clipfailed") or got no answer goes again.
/// </summary>
public sealed partial class SessionView
{
    /// <summary>Files from the remote clipboard are fetched up to this much; more would hold the clipboard for too long.</summary>
    private const long MaxFetch = 2L * 1024 * 1024 * 1024;

    /// <summary>A picture goes to the session in pieces of this size (Matgate takes no message over 1 MB from an app).</summary>
    private const int ClipChunk = 256 * 1024;

    /// <summary>How often the clipboard's change number is read while the view is shown.</summary>
    private static readonly TimeSpan ClipboardPoll = TimeSpan.FromMilliseconds(400);

    /// <summary>How long a send waits for the session's answer before it counts as lost (and goes again) - also how long Shift+Insert waits.</summary>
    internal static TimeSpan ClipAnswerWait { get; set; } = TimeSpan.FromSeconds(3);

    // What both sides have, as a fingerprint: set once one side's clipboard reached the other, so nothing goes back and forth.
    private string _clipFingerprint = "";

    // What went to the session and is not answered yet (screen.clip.done / "clipfailed"), and since when.
    private string? _clipSent;
    private long _clipSentAt;
    private TaskCompletionSource<bool>? _clipAnswer;

    // What is being written to this computer's clipboard from the session: reading it back meanwhile is no copy of the user's.
    private string? _clipIncoming;

    private readonly SemaphoreSlim _clipGate = new(1, 1);
    private readonly DispatcherTimer _clipWatch = new() { Interval = ClipboardPoll };
    private long? _clipSequence;
    private CancellationTokenSource? _fetching;

    /// <summary>What the clipboard did last (tests, the bar).</summary>
    internal string ClipboardNote { get; private set; } = "";

    /// <summary>Whether the clipboard's change number is being watched (while the view is shown).</summary>
    internal bool WatchesClipboard => _clipWatch.IsEnabled;

    /// <summary>Whether this session has a clipboard now: connected, a picture, not a desk session (none yet, plan step 9.2), not only watching.</summary>
    private bool SharesClipboard => _isConnected && IsScreen && !IsDesk && _backend is not (null or MatgateScreen { WatchOnly: true });

    /// <summary>This computer's clipboard to the session, when it changed since both sides last agreed.</summary>
    internal Task SyncClipboardAsync() => SyncClipboardAsync(paste: false);

    /// <summary>
    /// This computer's clipboard to the session when it changed; with <paramref name="paste"/> the session pastes it once it has it (the
    /// engine presses Ctrl+V there). True when something went over.
    /// </summary>
    private async Task<bool> SyncClipboardAsync(bool paste)
    {
        if (!SharesClipboard || _backend is not { } backend || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return false;
        }

        // One at a time. A sync asked for while one runs is that one's; a paste waits for it - else Ctrl+V would reach the session before the copy.
        if (paste)
        {
            await _clipGate.WaitAsync();
        }
        else if (!await _clipGate.WaitAsync(0))
        {
            return false;
        }

        try
        {
            if (await ReadLocalAsync(clipboard, backend) is not { } offer || offer.Fingerprint == _clipFingerprint || offer.Fingerprint == _clipIncoming)
            {
                return false;
            }

            // On its way and not answered yet: a sync leaves it be; a paste sends it again with "paste", so the session pastes this and not
            // what it had before (Ctrl+V right after Alt+Tab, while the copy is still on its way).
            if (!paste && offer.Fingerprint == _clipSent && Environment.TickCount64 - _clipSentAt < ClipAnswerWait.TotalMilliseconds)
            {
                return false;
            }

            _clipSent = offer.Fingerprint;
            _clipSentAt = Environment.TickCount64;
            _clipAnswer?.TrySetResult(false);
            _clipAnswer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            offer.Send(backend, paste);
            ClipboardNote = offer.Note;
            return true;
        }
        finally
        {
            _clipGate.Release();
        }
    }

    /// <summary>What this computer's clipboard would give the session, and how it goes there.</summary>
    private sealed record ClipOffer(string Fingerprint, string Note, Action<IScreenBackend, bool> Send);

    /// <summary>
    /// This computer's clipboard as the session takes it: files (RDP), else text, else a picture. Text before a picture: Excel, Word,
    /// Outlook and others put a picture of the copied text next to it - the text is what was meant. Each kind is read on its own, so one
    /// that cannot be read (another program holds the clipboard, a format that fails) does not cost the others.
    /// </summary>
    private async Task<ClipOffer?> ReadLocalAsync(IClipboard clipboard, IScreenBackend backend)
    {
        if (backend.ClipFiles && backend is IScreenLocalClipboard local
            && await ReadAsync(clipboard.TryGetFilesAsync, "files") is { Length: > 0 } items
            && items.Select(item => item.TryGetLocalPath()).OfType<string>().ToList() is { Count: > 0 } paths)
        {
            return new ClipOffer(
                "files:" + string.Join("|", paths),
                paths.Count == 1 ? T("1 Datei in der Zwischenablage der Sitzung", "1 file on the session’s clipboard") : F("{0} Dateien in der Zwischenablage der Sitzung", "{0} files on the session’s clipboard", paths.Count),
                (_, paste) => local.ClipLocalFiles(paths, paste));
        }

        if (await ReadAsync(clipboard.TryGetTextAsync, "text") is { Length: > 0 } text)
        {
            return new ClipOffer(
                "text:" + text,
                T("Text in der Zwischenablage der Sitzung", "Text on the session’s clipboard"),
                (target, paste) => target.Clip("screen.clip.set", new JsonObject { ["paste"] = paste }, Encoding.UTF8.GetBytes(text)));
        }

        if (!backend.ClipImages || await ReadAsync(clipboard.TryGetBitmapAsync, "picture") is not { } bitmap)
        {
            return null;
        }

        try
        {
            using (bitmap)
            {
                var (dib, fingerprint) = Dib(bitmap);
                return new ClipOffer(fingerprint, T("Bild in der Zwischenablage der Sitzung", "Picture on the session’s clipboard"), (target, paste) => SendPicture(target, dib, paste));
            }
        }
        catch (Exception exception) when (IsClipboardError(exception))
        {
            Log.Warning($"Session {_connection.Id}: the picture on this computer's clipboard could not be read: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    /// <summary>A picture to the session as the engine takes files: begin, the bitmap in pieces, end (it announces it then).</summary>
    private static void SendPicture(IScreenBackend backend, byte[] dib, bool paste)
    {
        var id = Guid.NewGuid().ToString("N");
        backend.Clip("screen.clip.begin", new JsonObject { ["id"] = id, ["kind"] = "image", ["paste"] = paste, ["files"] = new JsonArray(new JsonObject { ["name"] = "bild.bmp", ["size"] = dib.Length }) }, default);
        for (var offset = 0; offset < dib.Length; offset += ClipChunk)
        {
            backend.Clip("screen.clip.chunk", EngineJson(new JsonObject { ["id"] = id, ["index"] = 0, ["offset"] = offset }), dib.AsMemory(offset, Math.Min(ClipChunk, dib.Length - offset)));
        }

        backend.Clip("screen.clip.end", new JsonObject { ["id"] = id }, default);
    }

    private async Task<T?> ReadAsync<T>(Func<Task<T?>> read, string what)
        where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception exception) when (IsClipboardError(exception))
        {
            Log.Warning($"Session {_connection.Id}: the {what} on this computer's clipboard could not be read: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    /// <summary>What reading or writing a clipboard throws when another program holds it or a format fails (Avalonia tries ten times first).</summary>
    private static bool IsClipboardError(Exception exception) =>
        exception is TimeoutException or IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException
            or NotSupportedException or ExternalException or ObjectDisposedException;

    /// <summary>
    /// The session's answer to what went there (UI thread): taken - both sides have it now -, or not ("clipfailed") - nothing is agreed
    /// any more, so the next sync, focus or paste sends it again.
    /// </summary>
    private void ClipAnswered(bool taken)
    {
        if (taken)
        {
            if (_clipSent is { } sent)
            {
                _clipFingerprint = sent;
            }
        }
        else
        {
            _clipFingerprint = "";
        }

        _clipSent = null;
        _clipAnswer?.TrySetResult(taken);
    }

    /// <summary>A new connection: nothing is agreed with it yet.</summary>
    private void ResetClipboard()
    {
        _clipFingerprint = "";
        _clipSent = null;
        _clipAnswer?.TrySetResult(false);
        _clipSequence = ClipboardChanges.Sequence();
    }

    /// <summary>Waits until the session answered what went there last (or <see cref="ClipAnswerWait"/>); at once when nothing is on its way.</summary>
    private async Task WaitForClipAnswerAsync()
    {
        if (_clipSent is not null && _clipAnswer is { } answer)
        {
            await Task.WhenAny(answer.Task, Task.Delay(ClipAnswerWait));
        }
    }

    /// <summary>Something was copied on the remote desktop (any thread): text and pictures go to this computer's clipboard, files are fetched first.</summary>
    private void RemoteClipboard(JsonObject data, ReadOnlyMemory<byte> payload)
    {
        var kind = data["kind"]?.GetValue<string>() ?? "";
        switch (kind)
        {
            case "text":
                var text = Encoding.UTF8.GetString(payload.Span);
                Ui.Post(() => _ = SetLocalAsync(clipboard => clipboard.SetTextAsync(text), "text:" + text, T("Text aus der Sitzung in der Zwischenablage", "Text from the session on the clipboard")));
                break;
            case "image":
                var bmp = payload.ToArray();
                Ui.Post(() =>
                {
                    try
                    {
                        var bitmap = new Bitmap(new MemoryStream(bmp));
                        var (_, fingerprint) = Dib(bitmap);
                        _ = SetLocalAsync(clipboard => clipboard.SetBitmapAsync(bitmap), fingerprint, T("Bild aus der Sitzung in der Zwischenablage", "Picture from the session on the clipboard"));
                    }
                    catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        Log.Warning($"Session {_connection.Id}: a picture from the session could not be read: {exception.Message}");
                    }
                });
                break;
            case "files" when data["files"] is JsonArray files && data["token"]?.GetValue<string>() is { Length: > 0 } token:
                var list = files.OfType<JsonObject>()
                    .Select(file => new RemoteClipFile(file["name"]?.GetValue<string>() ?? "", file["size"]?.GetValue<long>() ?? 0, file["folder"]?.GetValue<bool>() ?? false))
                    .ToList();
                Ui.Post(() => _ = FetchAsync(token, list));
                break;
        }
    }

    private sealed record RemoteClipFile(string Name, long Size, bool Folder);

    /// <summary>
    /// Writes what the session copied to this computer's clipboard. Only once that worked do both sides agree on it: when another program
    /// held the clipboard, this computer keeps what it had - and nothing goes back to the session, which still has its own copy.
    /// </summary>
    private async Task<bool> SetLocalAsync(Func<IClipboard, Task> set, string fingerprint, string note)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return false;
        }

        _clipIncoming = fingerprint;
        try
        {
            await set(clipboard);
            _clipFingerprint = fingerprint;
            _clipSent = null; // the session's copy is newer than anything still on its way there
            ClipboardNote = note;
            return true;
        }
        catch (Exception exception) when (IsClipboardError(exception))
        {
            ClipboardNote = T("Die Zwischenablage dieses Computers war belegt – bitte in der Sitzung noch einmal kopieren.", "This computer’s clipboard was busy – please copy in the session again.");
            Log.Warning($"Session {_connection.Id}: clipboard from the session: {exception.GetType().Name}: {exception.Message}");
            return false;
        }
        finally
        {
            if (_clipIncoming == fingerprint)
            {
                _clipIncoming = null;
            }
        }
    }

    /// <summary>The files for the file manager of this computer. Linux: through X11 itself, Avalonia's own list of files arrives empty there.</summary>
    private async Task PutFilesAsync(IClipboard clipboard, IReadOnlyList<IStorageItem> items)
    {
        var paths = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToList();
        if (!OperatingSystem.IsLinux() || TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.HandleDescriptor != "XID" || !await Task.Run(() => LinuxDesk.WriteFiles(paths)))
        {
            await clipboard.SetFilesAsync(items);
        }
    }

    /// <summary>
    /// Files copied on the remote desktop: fetched into a folder of MatGate's (as they are named there, folders too) and then put on this
    /// computer's clipboard, so Explorer / Finder pastes them. A newer copy there stops an older fetch.
    /// </summary>
    private async Task FetchAsync(string token, IReadOnlyList<RemoteClipFile> files)
    {
        _fetching?.Cancel();
        var stop = new CancellationTokenSource();
        _fetching = stop;
        var total = files.Where(file => !file.Folder).Sum(file => file.Size);
        if (total > MaxFetch || _backend is not { } backend)
        {
            ClipboardNote = T("Die kopierten Dateien sind zu groß für die Zwischenablage (über 2 GB) – bitte ein freigegebenes Laufwerk nehmen.", "The copied files are too large for the clipboard (over 2 GB) – please use a shared drive.");
            _state.Text = $"{ClipboardNote}";
            return;
        }

        var folder = Path.Combine(AppPaths.TemporaryDirectory, "clipboard", token);
        var tops = new List<string>();
        long done = 0;
        try
        {
            Directory.CreateDirectory(folder);
            for (var index = 0; index < files.Count; index++)
            {
                var file = files[index];
                var relative = string.Join(Path.DirectorySeparatorChar, file.Name.Split('/', '\\').Where(part => part is not ("" or "." or "..")));
                if (relative.Length == 0)
                {
                    continue;
                }

                var path = Path.Combine(folder, relative);
                if (!relative.Contains(Path.DirectorySeparatorChar))
                {
                    tops.Add(path);
                }

                if (file.Folder)
                {
                    Directory.CreateDirectory(path);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                long offset = 0;
                while (offset < file.Size)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var piece = await backend.ClipReadAsync(token, index, offset, stop.Token);
                    if (piece.Data.Length == 0)
                    {
                        break;
                    }

                    await output.WriteAsync(piece.Data, stop.Token);
                    offset += piece.Data.Length;
                    done += piece.Data.Length;
                    _state.Text = F("Hole {0} Datei(en) aus der Sitzung … {1} %", "Fetching {0} file(s) from the session… {1}%", files.Count(entry => !entry.Folder), total == 0 ? 100 : done * 100 / total);
                }
            }

            if (TopLevel.GetTopLevel(this) is not { StorageProvider: { } storage })
            {
                return;
            }

            var items = new List<IStorageItem>();
            foreach (var top in tops.Distinct())
            {
                IStorageItem? item = Directory.Exists(top) ? await storage.TryGetFolderFromPathAsync(top) : await storage.TryGetFileFromPathAsync(top);
                if (item is not null)
                {
                    items.Add(item);
                }
            }

            var note = items.Count == 1 ? T("1 Datei aus der Sitzung in der Zwischenablage", "1 file from the session on the clipboard") : F("{0} Dateien aus der Sitzung in der Zwischenablage", "{0} files from the session on the clipboard", items.Count);
            await SetLocalAsync(clipboard => PutFilesAsync(clipboard, items), "files:" + string.Join("|", items.Select(item => item.TryGetLocalPath())), note);
            _state.Text = $"{ClipboardNote}";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is ScreenException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ClipboardNote = T("Die Dateien aus der Sitzung konnten nicht geholt werden: ", "The files from the session could not be fetched: ") + exception.Message;
            _state.Text = $"{ClipboardNote}";
            Log.Warning($"Session {_connection.Id}: {ClipboardNote}");
        }
    }

    /// <summary>A picture as a Windows bitmap without its file header (CF_DIB: BITMAPINFOHEADER, 32 bits, rows bottom up) and its fingerprint.</summary>
    private static (byte[] Dib, string Fingerprint) Dib(Bitmap bitmap)
    {
        var (width, height) = (bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        using var copy = new WriteableBitmap(bitmap.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        var pixels = new byte[width * height * 4];
        using (var target = copy.Lock())
        {
            bitmap.CopyPixels(target, AlphaFormat.Unpremul);
            for (var row = 0; row < height; row++)
            {
                Marshal.Copy(target.Address + row * target.RowBytes, pixels, (height - 1 - row) * width * 4, width * 4);
            }
        }

        var dib = new byte[40 + pixels.Length];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), height);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20), pixels.Length);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(24), 2835);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(28), 2835);
        pixels.CopyTo(dib, 40);
        return (dib, $"image:{width}x{height}:{Convert.ToHexString(SHA256.HashData(pixels))}");
    }

    /// <summary>The window came to the front again: whatever was copied meanwhile goes to the session.</summary>
    private void WindowActivated(object? sender, EventArgs e)
    {
        if (IsEffectivelyVisible)
        {
            Dispatcher.UIThread.Post(() => _ = SyncClipboardAsync());
        }
    }

    /// <summary>
    /// Twice a second while the view is shown: when the clipboard's change number moved (a copy anywhere on this computer, also while
    /// MatGate stays in front), the copy goes to the session at once. Where the system tells no number, the focus does it.
    /// </summary>
    internal void WatchClipboard()
    {
        if (!SharesClipboard || ClipboardChanges.Sequence() is not { } sequence)
        {
            return;
        }

        if (_clipSequence != sequence)
        {
            _clipSequence = sequence;
            _ = SyncClipboardAsync();
        }
    }
}
