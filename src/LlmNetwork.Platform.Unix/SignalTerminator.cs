using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LlmNetwork;

/// <summary>
/// Asks a process to exit with SIGTERM so a terminal app can restore the terminal, then sends SIGKILL if it is still
/// running after the grace period.
/// </summary>
internal sealed class SignalTerminator(TimeSpan? grace = null) : IProcessTerminator
{
    private const int SigKill = 9;
    private const int SigTerm = 15;
    private const int NoSuchProcess = 3; // ESRCH on Linux and macOS.

    private readonly TimeSpan _grace = grace ?? TimeSpan.FromSeconds(3);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    public bool TryTerminate(int pid)
    {
        if (pid <= 1)
            return false;
        if (!Signal(pid, SigTerm))
            return false;

        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < _grace)
        {
            if (!Signal(pid, 0))
                return true;
            Thread.Sleep(50);
        }
        Signal(pid, SigKill);
        return true;
    }

    /// <summary>False when the process no longer exists; other failures, such as no permission, throw.</summary>
    private static bool Signal(int pid, int signal)
    {
        if (Kill(pid, signal) == 0)
            return true;
        var error = Marshal.GetLastPInvokeError();
        return error == NoSuchProcess ? false : throw new Win32Exception(error);
    }
}

/// <summary>Records which processes a dry run would stop, without signalling them.</summary>
internal sealed class DryRunTerminator : IProcessTerminator
{
    private readonly List<int> _stopped = [];

    public IReadOnlyList<int> Stopped
    {
        get { lock (_stopped) return [.. _stopped]; }
    }

    public event Action<int>? Recorded;

    public bool TryTerminate(int pid)
    {
        lock (_stopped)
            _stopped.Add(pid);
        Recorded?.Invoke(pid);
        return true;
    }
}
