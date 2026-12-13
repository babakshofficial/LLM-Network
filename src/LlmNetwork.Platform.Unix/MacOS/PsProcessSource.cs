namespace LlmNetwork;

/// <summary>
/// Lists processes on macOS, which has no /proc. ps is asked twice, once for executable paths and once for command
/// lines, because both can contain spaces ("Claude Helper (Renderer)") and one combined line could not be split
/// reliably. The name is the executable's file name, as Activity Monitor shows it.
/// </summary>
internal sealed class PsProcessSource(ICommandRunner commands) : IProcessSource
{
    public IEnumerable<ProcessInfo> Enumerate()
    {
        var executables = Run("comm=");
        var commandLines = Run("args=");
        foreach (var (pid, executable) in executables)
        {
            yield return new ProcessInfo(pid, Path.GetFileName(executable), commandLines.GetValueOrDefault(pid, executable),
                executable);
        }
    }

    private Dictionary<int, string> Run(string column)
    {
        var result = commands.RunAsync("ps", ["-axww", "-o", "pid=", "-o", column]).GetAwaiter().GetResult();
        UnixCommands.EnsureSuccess(result);
        return Parse(result.Output);
    }

    /// <summary>Each line is a right-aligned PID, one space, then the value.</summary>
    internal static Dictionary<int, string> Parse(string output)
    {
        var processes = new Dictionary<int, string>();
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.TrimStart();
            var space = trimmed.IndexOf(' ');
            if (space > 0 && int.TryParse(trimmed.AsSpan(0, space), out var pid))
                processes[pid] = trimmed[(space + 1)..].TrimEnd();
        }
        return processes;
    }
}
