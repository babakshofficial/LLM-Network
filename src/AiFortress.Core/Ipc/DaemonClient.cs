using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AiFortress;

/// <summary>Talks to the background service. Requests may be sent from any thread.</summary>
internal sealed class DaemonClient : IAsyncDisposable
{
    private readonly Socket _socket;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<DaemonResponse>> _pending = new();
    private readonly Task _readLoop;
    private int _nextId;

    private DaemonClient(Socket socket)
    {
        _socket = socket;
        var stream = new NetworkStream(socket, ownsSocket: false);
        _reader = new StreamReader(stream, new UTF8Encoding(false));
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        _readLoop = Task.Run(ReadLoopAsync);
    }

    /// <summary>Pushed after <see cref="SubscribeAsync"/> whenever the service's state changes. Raised on a pool thread.</summary>
    public event Action<DaemonState>? StateChanged;

    /// <summary>The connection closed; pending and later requests fail.</summary>
    public event Action? Disconnected;

    public static async Task<DaemonClient> ConnectAsync(string? socketPath = null, CancellationToken cancellationToken = default)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath ?? DaemonProtocol.DefaultSocketPath), cancellationToken);
            return new DaemonClient(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public Task<DaemonResponse> GetStateAsync() => SendAsync(new(0, DaemonProtocol.GetState));
    public Task<DaemonResponse> SubscribeAsync() => SendAsync(new(0, DaemonProtocol.Subscribe));
    public Task<DaemonResponse> CheckNowAsync() => SendAsync(new(0, DaemonProtocol.CheckNow));
    public Task<DaemonResponse> SaveSettingsAsync(AppConfig config) => SendAsync(new(0, DaemonProtocol.SaveSettings, Config: config));
    public Task<DaemonResponse> SetTimeZoneAsync(string id) => SendAsync(new(0, DaemonProtocol.SetTimeZone, TimeZone: id));
    public Task<DaemonResponse> ShutdownAsync() => SendAsync(new(0, DaemonProtocol.Shutdown));
    public Task<DaemonResponse> ResumeAsync() => SendAsync(new(0, DaemonProtocol.Resume));

    public async Task<DaemonResponse> SendAsync(DaemonRequest request)
    {
        var id = Interlocked.Increment(ref _nextId);
        var reply = new TaskCompletionSource<DaemonResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        if (_readLoop.IsCompleted)
            reply.TrySetException(new IOException("The service connection is closed."));
        await _writeLock.WaitAsync();
        try
        {
            await _writer.WriteLineAsync(DaemonProtocol.Serialize(request with { Id = id }));
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _pending.TryRemove(id, out _);
            throw new IOException("The service connection is closed.", ex);
        }
        finally
        {
            _writeLock.Release();
        }
        return await reply.Task;
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await _reader.ReadLineAsync() is { } line)
            {
                var response = JsonSerializer.Deserialize<DaemonResponse>(line, DaemonProtocol.Json);
                if (response is null)
                    continue;
                if (response.Id == 0)
                {
                    if (response.State is { } state)
                        StateChanged?.Invoke(state);
                }
                else if (_pending.TryRemove(response.Id, out var reply))
                {
                    reply.TrySetResult(response);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or JsonException) { }
        finally
        {
            foreach (var id in _pending.Keys)
                if (_pending.TryRemove(id, out var reply))
                    reply.TrySetException(new IOException("The service connection is closed."));
            Disconnected?.Invoke();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { _socket.Shutdown(SocketShutdown.Both); }
        catch (SocketException) { }
        _socket.Dispose();
        await _readLoop;
        _writeLock.Dispose();
    }
}
