using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LlmNetwork;

/// <summary>
/// Serves the control protocol on a Unix domain socket anyone may connect to. Each connection's user is identified
/// from the kernel's peer credentials; only administrators may send privileged commands.
/// </summary>
internal sealed class DaemonServer : IAsyncDisposable
{
    private readonly DaemonHost _host;
    private readonly string _path;
    private readonly Func<uint, Task<bool>> _canModify;
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly List<Connection> _connections = [];
    private readonly CancellationTokenSource _stop = new();
    private Task _accept = Task.CompletedTask;

    public DaemonServer(DaemonHost host, string path, Func<uint, Task<bool>> canModify)
    {
        _host = host;
        _path = path;
        _canModify = canModify;
        _host.StateChanged += Broadcast;
    }

    public void Start()
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        if (File.Exists(_path))
            File.Delete(_path); // Left behind by a previous run that did not stop cleanly.
        _listener.Bind(new UnixDomainSocketEndPoint(_path));
        // Everyone may connect and read the status; privileged commands are checked per connection.
        File.SetUnixFileMode(_path, (UnixFileMode)0b110_110_110);
        _listener.Listen(16);
        _accept = AcceptLoopAsync();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket socket;
            try { socket = await _listener.AcceptAsync(_stop.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { break; }
            _ = Task.Run(() => ServeAsync(socket));
        }
    }

    private async Task ServeAsync(Socket socket)
    {
        using var stream = new NetworkStream(socket, ownsSocket: true);
        var connection = new Connection(stream);
        try
        {
            var canModify = await _canModify(PeerCredentials.GetUserId(socket));
            connection.CanModify = canModify;
            lock (_connections)
                _connections.Add(connection);

            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            while (!_stop.IsCancellationRequested && await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                var response = await RespondAsync(line, connection);
                await connection.SendAsync(response);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            lock (_connections)
                _connections.Remove(connection);
            connection.Dispose();
        }
    }

    private async Task<DaemonResponse> RespondAsync(string line, Connection connection)
    {
        DaemonRequest? request;
        try { request = JsonSerializer.Deserialize<DaemonRequest>(line, DaemonProtocol.Json); }
        catch (JsonException) { request = null; }
        if (request is null || request.Id <= 0 || string.IsNullOrEmpty(request.Command))
            return new DaemonResponse(-1, false, "BadRequest");

        if (DaemonProtocol.Privileged.Contains(request.Command) && !connection.CanModify)
            return new DaemonResponse(request.Id, false, DaemonProtocol.NotAuthorized,
                State: await _host.GetStateAsync() with { CanModify = false });

        if (request.Command == DaemonProtocol.Subscribe)
            connection.Subscribed = true;
        var response = await _host.HandleAsync(request);
        return response.State is { } state ? response with { State = state with { CanModify = connection.CanModify } } : response;
    }

    private void Broadcast(DaemonState state)
    {
        Connection[] subscribers;
        lock (_connections)
            subscribers = _connections.Where(connection => connection.Subscribed).ToArray();
        foreach (var connection in subscribers)
            _ = connection.SendAsync(new DaemonResponse(0, true, State: state with { CanModify = connection.CanModify }));
    }

    public async ValueTask DisposeAsync()
    {
        _host.StateChanged -= Broadcast;
        _stop.Cancel();
        _listener.Dispose();
        await _accept;
        Connection[] open;
        lock (_connections)
            open = [.. _connections];
        foreach (var connection in open)
            connection.Dispose();
        if (File.Exists(_path))
            File.Delete(_path);
        _stop.Dispose();
    }

    private sealed class Connection(Stream stream) : IDisposable
    {
        private readonly StreamWriter _writer = new(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        private readonly SemaphoreSlim _lock = new(1, 1);
        private bool _disposed;

        public bool CanModify { get; set; }
        public bool Subscribed { get; set; }

        /// <summary>Sends one line; a client that went away is simply dropped.</summary>
        public async Task SendAsync(DaemonResponse response)
        {
            var line = DaemonProtocol.Serialize(response);
            try
            {
                await _lock.WaitAsync();
            }
            catch (ObjectDisposedException) { return; }
            try
            {
                if (!_disposed)
                    await _writer.WriteLineAsync(line);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
            finally
            {
                try { _lock.Release(); }
                catch (ObjectDisposedException) { }
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            stream.Dispose();
        }
    }
}
