using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MatGate.Core.Infrastructure;
using MatGate.Core.Models;

namespace MatGate.Core.Business;

/// <summary>What runs in the terminal of a session: a shell over SSH (<see cref="SshSession"/>) or a program of an agent (<see cref="AgentTerminal"/>).</summary>
public interface ITerminalSession : IAsyncDisposable
{
    /// <summary>What the other side sent (any thread): the terminal reads it.</summary>
    event Action<byte[]>? Received;

    Task ConnectAsync(int columns, int rows, CancellationToken cancellationToken);

    /// <summary>Until the session ends; the reason (null: it simply ended).</summary>
    Task<string?> RunAsync(CancellationToken cancellationToken);

    void Send(ReadOnlySpan<byte> bytes);

    void Resize(int columns, int rows);
}

/// <summary>
/// A program of an agent in this app's terminal (Matgate's <c>/app/api/agent/&lt;id&gt;/terminal</c>): bytes both ways, its size and its end as small JSON messages. Leaving
/// does not end the program: opened again, the session comes back to it, and the agent shows what it wrote meanwhile.
/// </summary>
public sealed class AgentTerminal : ITerminalSession
{
    /// <summary>The terminal starts empty: the agent sends what was there again (RIS).</summary>
    private static readonly byte[] Clear = "\u001bc"u8.ToArray();

    private readonly RemoteConnection _connection;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string?> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<(byte[] Bytes, WebSocketMessageType Type)> _outgoing = Channel.CreateUnbounded<(byte[], WebSocketMessageType)>(new UnboundedChannelOptions { SingleReader = true });
    private WebSocket? _socket;
    private Task _reading = Task.CompletedTask;
    private Task _sending = Task.CompletedTask;

    public AgentTerminal(RemoteConnection connection)
    {
        if (connection.Agent?.Service.Kind != ConnectionKind.Terminal)
        {
            throw new BusinessException(T("Diese Verbindung ist kein Terminal eines Agenten.", "This connection is not a terminal of an agent."));
        }

        _connection = connection;
    }

    /// <inheritdoc />
    public event Action<byte[]>? Received;

    /// <inheritdoc />
    public async Task ConnectAsync(int columns, int rows, CancellationToken cancellationToken)
    {
        var (account, token, agent) = MatgateService.SignedInFor(_connection);
        var query = $"plugin={Uri.EscapeDataString(_connection.Agent!.Service.Id)}&session={_connection.Id:N}&cols={columns}&rows={rows}";
        var socket = await MatgateRelay.ConnectAsync(MatgateAgents.Address(account.ServerUrl, agent, "terminal", query, webSocket: true), token, account, cancellationToken);
        _socket = socket;
        Received?.Invoke(Clear);
        _reading = Task.Run(() => ReadAsync(socket), CancellationToken.None);
        _sending = Task.Run(() => SendAllAsync(socket), CancellationToken.None);
        using var registration = cancellationToken.Register(() => _ready.TrySetCanceled(cancellationToken));
        await _ready.Task;
        LibraryService.MarkUsed(_connection.Id);
    }

    /// <inheritdoc />
    public async Task<string?> RunAsync(CancellationToken cancellationToken) => await _ended.Task.WaitAsync(cancellationToken);

    /// <inheritdoc />
    public void Send(ReadOnlySpan<byte> bytes) => _outgoing.Writer.TryWrite((bytes.ToArray(), WebSocketMessageType.Binary));

    /// <inheritdoc />
    public void Resize(int columns, int rows) =>
        _outgoing.Writer.TryWrite((JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["type"] = "resize", ["cols"] = columns, ["rows"] = rows }), WebSocketMessageType.Text));

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _outgoing.Writer.TryComplete();
        if (_socket is { } socket)
        {
            // What was typed last still goes there (Matgate closes the socket without an answer of its own).
            await Task.WhenAny(_sending, Task.Delay(TimeSpan.FromSeconds(1)));
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
                }
            }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
            }

            _stop.Cancel();
            await Task.WhenAny(_reading, Task.Delay(TimeSpan.FromSeconds(3)));
            socket.Dispose();
        }

        _ready.TrySetCanceled();
        _ended.TrySetResult(null);
    }

    private async Task SendAllAsync(WebSocket socket)
    {
        try
        {
            await foreach (var (bytes, type) in _outgoing.Reader.ReadAllAsync(_stop.Token))
            {
                await socket.SendAsync(bytes, type, endOfMessage: true, _stop.Token);
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The reading side says that the connection is gone.
        }
    }

    private async Task ReadAsync(WebSocket socket)
    {
        string? reason = T("Die Verbindung zum MatGate-Server ist abgerissen.", "The connection to the MatGate server was lost.");
        try
        {
            var buffer = new byte[64 * 1024];
            using var message = new MemoryStream();
            while (true)
            {
                var received = await socket.ReceiveAsync(buffer, _stop.Token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                message.Write(buffer, 0, received.Count);
                if (!received.EndOfMessage)
                {
                    continue;
                }

                var bytes = message.ToArray();
                message.SetLength(0);
                if (received.MessageType == WebSocketMessageType.Binary)
                {
                    Received?.Invoke(bytes);
                }
                else if (Told(bytes, out var words))
                {
                    reason = words;
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or JsonException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested)
            {
                Log.Warning($"Agent terminal {_connection.Id}: {exception.GetType().Name}: {exception.Message}");
            }
        }

        _ready.TrySetException(new BusinessException(reason ?? T("Das Programm wurde beendet.", "The program ended.")));
        _ended.TrySetResult(reason);
    }

    // What Matgate says beside the program's own output; true: the session is over, with the reason (null: the program ended).
    private bool Told(byte[] json, out string? reason)
    {
        using var document = JsonDocument.Parse(json);
        string? Word(string name) => document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        reason = null;
        switch (Word("type"))
        {
            case "ready":
                _ready.TrySetResult();
                return false;
            case "error":
                reason = Word("message") is { Length: > 0 } message ? message : T("Der Agent hat das Programm nicht gestartet.", "The agent did not start the program.");
                return true;
            case "lost":
                reason = T("Der Agent ist nicht mehr verbunden.", "The agent is no longer connected.");
                return true;
            case "exit":
                return true;
            default:
                return false;
        }
    }
}
