using System.Text;

namespace AiFortress;

/// <summary>
/// /etc/hosts on Linux and macOS. Writes go to the file the path finally points at (on macOS /etc is a link to
/// /private/etc), replace it atomically with the same permissions, and keep a copy of the original first.
/// </summary>
/// <param name="stateDirectory">Where the backup of the original goes.</param>
/// <param name="flushCommands">Resolver caches to clear after a change; each runs only when its tool is installed.</param>
internal sealed class EtcHostsFile(ICommandRunner commands, UnixRoot root, Func<string, bool> hasCommand,
    string? stateDirectory = null, IReadOnlyList<string[]>? flushCommands = null) : IHostsFileController
{
    internal const string HostsPath = "/etc/hosts";
    internal const string BackupFileName = "hosts.bak";

    /// <summary>systemd-resolved and nscd, either of which may be present.</summary>
    internal static readonly string[][] LinuxFlush = [["resolvectl", "flush-caches"], ["nscd", "-i", "hosts"]];

    /// <summary>The directory service cache and mDNSResponder, which answers lookups on macOS.</summary>
    internal static readonly string[][] MacFlush = [["dscacheutil", "-flushcache"], ["killall", "-HUP", "mDNSResponder"]];

    private readonly string _backupPath = Path.Combine(stateDirectory ?? UnixLayout.Linux.StateDirectory, BackupFileName);
    private readonly IReadOnlyList<string[]> _flushCommands = flushCommands ?? LinuxFlush;

    private bool _backedUp;
    private string? _relabel;

    public HostsMarkers Markers => HostsMarkers.Unix;

    public string[] ReadLines() => File.ReadAllLines(root.Map(HostsPath));

    public void ReplaceLines(IReadOnlyList<string> lines)
    {
        var target = ResolveTarget(root.Map(HostsPath));
        if (!_backedUp)
        {
            var backup = root.Map(_backupPath);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.Copy(target, backup, overwrite: true);
            _backedUp = true;
        }

        var temporary = Path.Combine(Path.GetDirectoryName(target)!,
            "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                foreach (var line in lines)
                    writer.Write(line + "\n");
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.SetUnixFileMode(temporary, File.GetUnixFileMode(target));
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }

        // A file renamed into /etc keeps the temporary file's SELinux label; restore the one hosts should have.
        if (root.IsSystem && Directory.Exists("/sys/fs/selinux") && hasCommand("restorecon"))
            _relabel = target;
    }

    /// <summary>
    /// Clears resolver caches that would otherwise keep serving old answers. A cache is not always present or
    /// running, so its absence or failure is not an error; a failed SELinux relabel is.
    /// </summary>
    public async Task FlushDnsAsync()
    {
        if (_relabel is { } path)
        {
            UnixCommands.EnsureSuccess(await commands.RunAsync("restorecon", [path]));
            _relabel = null;
        }
        foreach (var command in _flushCommands)
            if (hasCommand(command[0]))
                await commands.RunAsync(command[0], command[1..]);
    }

    private static string ResolveTarget(string path) =>
        new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
}
