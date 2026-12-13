using System.Net.Sockets;
using System.Text;

namespace AiFortress;

/// <summary>
/// One tray per user. The first instance listens on a per-user socket; a later launch asks it to show the panel and
/// exits, as the Windows app does with its named event.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Socket _listener;
    private readonly string _path;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Socket listener, string path)
    {
        _listener = listener;
        _path = path;
        _ = AcceptAsync();
    }

    public event Action? ShowRequested;

    public static string DefaultPath
    {
        get
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var directory = !string.IsNullOrEmpty(runtime) ? runtime : Path.GetTempPath(); // macOS: a per-user folder.
            return Path.Combine(directory, "llm-network-tray.sock");
        }
    }

    /// <summary>Null when another instance already runs; it has then been asked to show itself if <paramref name="show"/>.</summary>
    public static SingleInstance? TryAcquire(string path, bool show)
    {
        using (var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            try
            {
                probe.Connect(new UnixDomainSocketEndPoint(path));
                if (show)
                    probe.Send(Encoding.ASCII.GetBytes("show\n"));
                return null;
            }
            catch (SocketException)
            {
                // Nobody is listening; a socket file left by a crashed instance is replaced below.
            }
        }
        if (File.Exists(path))
            File.Delete(path);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        listener.Listen(4);
        return new SingleInstance(listener, path);
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var connection = await _listener.AcceptAsync(_stop.Token);
                var buffer = new byte[16];
                var read = await connection.ReceiveAsync(buffer, SocketFlags.None, _stop.Token);
                if (Encoding.ASCII.GetString(buffer, 0, read).StartsWith("show", StringComparison.Ordinal))
                    ShowRequested?.Invoke();
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { break; }
            catch (SocketException) { }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        if (File.Exists(_path))
            File.Delete(_path);
        _stop.Dispose();
    }
}
