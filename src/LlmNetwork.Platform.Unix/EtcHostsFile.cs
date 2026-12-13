using System.Text;

namespace LlmNetwork;

/// <summary>
/// /etc/hosts on Linux and macOS. Writes go to the file the path finally points at (on macOS /etc is a link to
/// /private/etc), replace it atomically with the same permissions, and keep a copy of the original first.
/// </summary>
internal sealed class EtcHostsFile(ICommandRunner commands, UnixRoot root, Func<string, bool> hasCommand) : IHostsFileController
{
    internal const string HostsPath = "/etc/hosts";
    internal const string BackupPath = "/var/lib/llm-network/hosts.bak";

    private bool _backedUp;
    private string? _relabel;

    public string[] ReadLines() => File.ReadAllLines(root.Map(HostsPath));

    public void ReplaceLines(IReadOnlyList<string> lines)
    {
        var target = ResolveTarget(root.Map(HostsPath));
        if (!_backedUp)
        {
            var backup = root.Map(BackupPath);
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
    /// Clears resolver caches that would otherwise keep serving old answers. Neither cache is always present, so
    /// their absence or failure is not an error; a failed SELinux relabel is.
    /// </summary>
    public async Task FlushDnsAsync()
    {
        if (_relabel is { } path)
        {
            UnixCommands.EnsureSuccess(await commands.RunAsync("restorecon", [path]));
            _relabel = null;
        }
        if (hasCommand("resolvectl"))
            await commands.RunAsync("resolvectl", ["flush-caches"]);
        if (hasCommand("nscd"))
            await commands.RunAsync("nscd", ["-i", "hosts"]);
    }

    private static string ResolveTarget(string path) =>
        new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
}
