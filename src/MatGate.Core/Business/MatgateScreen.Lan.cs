using System.Text.Json;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Matgate.Display.Video;
using MatGate.Core.Infrastructure;

namespace MatGate.Core.Business;

/// <summary>
/// PyroWave over a direct connection in the local network (step 15 of docs/thixdesk-plan.md in Matgate), the viewer's side of a desk session. With
/// <see cref="Models.AppSettings.SessionPyrowave"/> on, the session opens as before (tiles over the server) and then asks the other computer for the direct
/// connection (<c>screen.lan.request</c>): this computer listens (a port for this session, a certificate made now, a token) and dials what the other one offers.
/// Once one of the two stands, the pictures come as PyroWave on it, and acknowledgements and input go on it (<see cref="DeskLanOps.DirectFromViewer"/>); everything
/// else stays on the server. When it ends, the other computer goes back to tiles over the server by itself.
/// </summary>
public sealed partial class MatgateScreen
{
    /// <summary>How long the session waits for the other computer's offer (an older program never answers).</summary>
    internal static TimeSpan LanOfferWait { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The listener of this computer for one session (tests: one on 127.0.0.1, or none).</summary>
    internal static Func<DeskLanListener?> OpenLanListener { get; set; } = DefaultLanListener;

    /// <summary>Why PyroWave does not run on this computer; null: it does (tests: without a graphics card).</summary>
    internal static Func<string?> PyrowaveProblem { get; set; } = DefaultPyrowaveProblem;

    private readonly BgrxPicture _wavePicture = new();
    private readonly object _lanGate = new();
    private bool _wantsLan;
    private DeskLanListener? _lanListener;
    private DeskLanConnection? _lan;
    private volatile string? _lanNote;
    private int _lanAsked;

    // Under _frameGate. The first: the frame holds a picture of the direct connection, so a tile still on its way over the server is older than it. The others: the
    // server's screen.monitor said PyroWave, and later that the other computer went back - a picture left in the direct connection's buffer is then the older one.
    private bool _waveShown;
    private bool _waveAnnounced;
    private bool _waveOver;

    /// <summary>There is a PyroWave for this system at all (not on a Mac with an Intel processor).</summary>
    public static bool HasPyrowave => Pyrowave.HasBuild;

    /// <summary>The pictures come directly from the other computer, as PyroWave.</summary>
    public bool IsDirect
    {
        get
        {
            lock (_frameGate)
            {
                return _waveShown && DirectPeer is not null;
            }
        }
    }

    /// <summary>The address of the other computer the direct connection goes to; null without one.</summary>
    public string? DirectPeer
    {
        get
        {
            lock (_lanGate)
            {
                return _lan is { IsOpen: true } lan ? lan.Remote : null;
            }
        }
    }

    /// <summary>Why there is no direct connection although the settings ask for it, in words; null when it stands or is not wanted.</summary>
    public string? LanNote => _lanNote;

    /// <summary>How the picture of a desk session comes, in words; null: not a desk session.</summary>
    public string? PictureText => _desk is null
        ? null
        : IsDirect && DirectPeer is { } peer
            ? F("PyroWave, direkt im LAN mit {0}", "PyroWave, direct in the local network with {0}", peer)
            : T("Kacheln (verlustfrei)", "Tiles (lossless)") + (_lanNote is { } note ? $" – PyroWave: {note}" : "");

    internal static DeskLanListener? DefaultLanListener() => DeskLanListener.Open();

    internal static string? DefaultPyrowaveProblem() => HasPyrowave
        ? Pyrowave.UnavailableReason
        : T("auf einem Mac mit Intel-Prozessor gibt es PyroWave nicht", "PyroWave is not available on a Mac with an Intel processor");

    // After the first screen.ready: ask for the direct connection when the settings want it.
    private void StartLan()
    {
        if (_wantsLan && Interlocked.Exchange(ref _lanAsked, 1) == 0)
        {
            _ = Task.Run(RequestLanAsync);
        }
    }

    private async Task RequestLanAsync()
    {
        try
        {
            if (!await ServerCarriesLanAsync())
            {
                _lanNote = DeskLanWords.ServerWithout;
                return;
            }

            if (PyrowaveProblem() is { } problem)
            {
                Log.Info($"Desk session {_desk!.DeskId}: no PyroWave - {problem}");
                _lanNote = DeskLanWords.NotHere(problem);
                return;
            }

            var listener = OpenLanListener();
            lock (_lanGate)
            {
                _lanListener = listener;
            }

            if (_stop.IsCancellationRequested)
            {
                CloseLanListener();
                return;
            }

            _lanNote = DeskLanWords.Connecting;
            await SendAsync(DeskLanOps.Request, ToData(new DeskLanRequest(_desk!.Session, listener?.Endpoint, "auto")));
            await Task.Delay(LanOfferWait, _stop.Token);
            if (_lanNote == DeskLanWords.Connecting && DirectPeer is null)
            {
                _lanNote = DeskLanWords.HostWithout;
                CloseLanListener();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"Desk session {_desk!.DeskId}: the direct connection did not start - {exception.Message}");
            _lanNote = DeskLanWords.Reason(null);
            CloseLanListener();
        }
    }

    // What the account knows of its server may be older than the server: asked again before the answer is no.
    private async Task<bool> ServerCarriesLanAsync()
    {
        var id = _desk!.Account.Id;
        return (DeskServers.Find(id) ?? _desk.Account).CanGoDirect
            || (await DeskServers.RecheckAsync(id, _stop.Token)).Info?.Features?.Contains(DeskApi.FeatureLan, StringComparer.Ordinal) == true;
    }

    private void HandleLan(string op, JsonObject data)
    {
        if (!_wantsLan)
        {
            return;
        }

        if (op == DeskLanOps.State)
        {
            LanState(ScreenText(data, "state"), ScreenText(data, "reason"));
            return;
        }

        LanOffer(data);
    }

    // screen.lan.offer: where the other computer listens (or nothing: it dials this one). Both at once; the first that stands wins.
    private void LanOffer(JsonObject data)
    {
        DeskLanOffer? offer;
        try
        {
            offer = data.Deserialize<DeskLanOffer>(DeskApi.Json);
        }
        catch (JsonException)
        {
            return;
        }

        if (offer is null || offer.Session != _desk!.Session || DirectPeer is not null)
        {
            return;
        }

        var theirs = offer.Listen is { } endpoint && endpoint.Problem() is null ? endpoint : null;
        _ = Task.Run(() => ConnectLanAsync(theirs));
    }

    private async Task ConnectLanAsync(DeskLanEndpoint? theirs)
    {
        DeskLanListener? mine;
        lock (_lanGate)
        {
            mine = _lanListener;
        }

        try
        {
            var connection = await DeskLan.ConnectAsync(mine, theirs, _desk!.Session, _stop.Token);
            CloseLanListener();
            if (connection is null)
            {
                _lanNote = DeskLanWords.Reason(DeskLanReasons.Unreachable);
                return;
            }

            lock (_lanGate)
            {
                if (_stop.IsCancellationRequested || _lan is not null)
                {
                    connection.Dispose();
                    return;
                }

                _lan = connection;
            }

            Log.Info($"Desk session {_desk.DeskId}: direct connection with {connection.Remote}");
            await ReceiveLanAsync(connection);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Log.Warning($"Desk session {_desk!.DeskId}: the direct connection failed - {exception.Message}");
            _lanNote = DeskLanWords.Reason(DeskLanReasons.Lost);
            EndLan();
        }
    }

    private void LanState(string? state, string? reason)
    {
        switch (state)
        {
            case DeskLanStates.Direct:
                _lanNote = null;
                break;
            case DeskLanStates.Ended or DeskLanStates.Unavailable:
                EndLan();
                _lanNote = DeskLanWords.Reason(reason);
                break;
        }
    }

    // The pictures on the direct connection. The decoder belongs to this loop alone: nothing else touches or frees it while it decodes.
    private async Task ReceiveLanAsync(DeskLanConnection connection)
    {
        PyrowaveDecoder? decoder = null;
        try
        {
            while (await connection.ReceiveAsync(_stop.Token) is { } frame)
            {
                Interlocked.Add(ref _received, frame.Payload.Length);
                if (frame.Op != "screen.video" || frame.Text("picture") != DeskApi.PicturePyrowave || frame.Data is not { } data)
                {
                    continue;
                }

                var (width, height) = (Number(data, "width"), Number(data, "height"));
                if (width > 0 && height > 0 && width % 2 == 0 && height % 2 == 0 && width <= 8192 && height <= 8192)
                {
                    try
                    {
                        if (decoder is null || decoder.Width != width || decoder.Height != height)
                        {
                            decoder?.Dispose();
                            decoder = null;
                            decoder = new PyrowaveDecoder(width, height);
                        }

                        if (decoder.Decode(frame.Payload.Span, _wavePicture))
                        {
                            ShowWave();
                        }
                    }
                    catch (InvalidOperationException exception)
                    {
                        Log.Warning($"Desk session {_desk!.DeskId}: PyroWave - {exception.Message}");
                    }
                }

                Post("screen.ack", new JsonObject { ["seq"] = frame.Long("seq") });
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            decoder?.Dispose();
        }

        if (!_stop.IsCancellationRequested)
        {
            _lanNote ??= DeskLanWords.Reason(DeskLanReasons.Lost);
        }

        EndLan();
    }

    // The decoded picture into the frame. The frame has the size of the other computer's screen (the pointer counts in it); a very large screen is sent at half its size.
    private void ShowWave()
    {
        int width, height;
        lock (_frameGate)
        {
            if (_waveOver)
            {
                return;
            }

            if (_pixels is null)
            {
                Allocate(_wavePicture.Width, _wavePicture.Height);
            }

            CopyPicture(_wavePicture.Pixels, _wavePicture.Width, _wavePicture.Height, _pixels!, _width, _height);
            _waveShown = true;
            (width, height) = (_width, _height);
        }

        _host.Dirty(0, 0, width, height);
    }

    /// <summary>A BGRX picture into a frame: as it is when the sizes match (one line or column may be missing: the codec takes even sizes only), else stretched.</summary>
    internal static void CopyPicture(ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, Span<byte> target, int width, int height)
    {
        if (Math.Abs(width - sourceWidth) <= 1 && Math.Abs(height - sourceHeight) <= 1)
        {
            var bytes = Math.Min(width, sourceWidth) * 4;
            for (var line = 0; line < Math.Min(height, sourceHeight); line++)
            {
                source.Slice(line * sourceWidth * 4, bytes).CopyTo(target[(line * width * 4)..]);
            }

            return;
        }

        var from = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(source);
        var to = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(target);
        for (var y = 0; y < height; y++)
        {
            var row = from.Slice((int)((long)y * sourceHeight / height) * sourceWidth, sourceWidth);
            var line = to.Slice(y * width, width);
            for (var x = 0; x < width; x++)
            {
                line[x] = row[(int)((long)x * sourceWidth / width)];
            }
        }
    }

    // screen.monitor names the picture that follows: PyroWave (direct), or tiles again after it. Under _frameGate; true = the other computer went back to the server.
    private bool WaveEnds(string? picture)
    {
        if (picture == DeskApi.PicturePyrowave)
        {
            _waveAnnounced = true;
            return false;
        }

        if (!_waveAnnounced || _waveOver)
        {
            return false;
        }

        _waveOver = true;
        _waveShown = false;
        return true;
    }

    // Acknowledgements and input go on the direct connection while it stands; false = the server's way.
    private bool SendDirect(string op, JsonObject data)
    {
        if (_desk is null || !DeskLanOps.DirectFromViewer(op))
        {
            return false;
        }

        DeskLanConnection? lan;
        lock (_lanGate)
        {
            lan = _lan;
        }

        if (lan is not { IsOpen: true })
        {
            return false;
        }

        var frame = new AgentFrame { Kind = "evt", Op = op, Data = (JsonObject)data.DeepClone() };
        frame.Data["session"] = _desk.Session;
        _ = SendLanAsync(lan, frame);
        return true;
    }

    private async Task SendLanAsync(DeskLanConnection lan, AgentFrame frame)
    {
        try
        {
            await lan.SendAsync(frame, _stop.Token);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException or NotSupportedException)
        {
            EndLan();
        }
    }

    private void CloseLanListener()
    {
        DeskLanListener? listener;
        lock (_lanGate)
        {
            listener = _lanListener;
            _lanListener = null;
        }

        listener?.Dispose();
    }

    // The direct connection is over (or was never made); what comes over the server counts again.
    private void EndLan()
    {
        CloseLanListener();
        DeskLanConnection? lan;
        lock (_lanGate)
        {
            lan = _lan;
            _lan = null;
        }

        lan?.Dispose();
        lock (_frameGate)
        {
            _waveShown = false;
        }
    }
}

/// <summary>The words of the direct connection in the local network.</summary>
public static class DeskLanWords
{
    public static string Connecting => T("Direktverbindung wird aufgebaut …", "setting up the direct connection…");

    public static string ServerWithout => T("der Server kennt die Direktverbindung nicht", "the server does not know the direct connection");

    public static string HostWithout => T("das Programm am anderen PC kennt die Direktverbindung nicht", "the program on the other PC does not know the direct connection");

    public static string NotHere(string problem) => F("läuft auf diesem PC nicht ({0})", "does not run on this PC ({0})", problem);

    public static string Reason(string? reason) => reason switch
    {
        DeskLanReasons.Codec => T("läuft am anderen PC nicht (keine passende Grafikkarte)", "does not run on the other PC (no suitable graphics card)"),
        DeskLanReasons.Platform => T("das System des anderen PCs kann es nicht", "the other PC’s system cannot do it"),
        DeskLanReasons.NoAddress => T("kein gemeinsames lokales Netz gefunden", "no shared local network found"),
        DeskLanReasons.Unreachable => T("die PCs erreichen sich im lokalen Netz nicht (anderes Netz oder eine Firewall)", "the PCs cannot reach each other in the local network (another network or a firewall)"),
        DeskLanReasons.Anonymous => T("nicht in anonymen Sitzungen", "not in anonymous sessions"),
        DeskLanReasons.Off => T("am anderen PC ausgeschaltet", "switched off on the other PC"),
        DeskLanReasons.Viewer => T("beendet", "ended"),
        DeskLanReasons.Busy => T("am anderen PC läuft schon eine Direktverbindung", "a direct connection is already running on the other PC"),
        DeskLanReasons.Lost => T("die Direktverbindung ist abgerissen", "the direct connection was lost"),
        _ => T("die Direktverbindung kam nicht zustande", "the direct connection could not be made"),
    };
}
