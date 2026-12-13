namespace AiFortress;

/// <summary>
/// Lists processes from /proc. The name is the command name the kernel records (what ps shows); the command line is
/// its arguments joined by spaces. Processes that exit while being read are skipped.
/// </summary>
internal sealed class ProcFsProcessSource(UnixRoot root) : IProcessSource
{
    public IEnumerable<ProcessInfo> Enumerate()
    {
        foreach (var directory in Directory.EnumerateDirectories(root.Map("/proc")))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid) || pid <= 0)
                continue;
            var process = Read(directory, pid);
            if (process is not null)
                yield return process;
        }
    }

    private static ProcessInfo? Read(string directory, int pid)
    {
        try
        {
            var name = File.ReadAllText(Path.Combine(directory, "comm")).TrimEnd('\n');
            var commandLine = File.ReadAllText(Path.Combine(directory, "cmdline")).Replace('\0', ' ').Trim();
            return new ProcessInfo(pid, name, commandLine, ReadExecutable(directory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // Exited while being read.
        }
    }

    private static string? ReadExecutable(string directory)
    {
        // Only readable for other users' processes when running as root.
        try { return new FileInfo(Path.Combine(directory, "exe")).LinkTarget; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
