namespace AiFortress;

/// <summary>The system hosts file, replaced atomically and followed by a DNS cache flush.</summary>
internal sealed class WindowsHostsFile(ICommandRunner commands, string? path = null) : IHostsFileController
{
    private readonly string _path = path ?? Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");

    public HostsMarkers Markers => HostsMarkers.Windows;

    public string[] ReadLines() => File.ReadAllLines(_path);

    public void ReplaceLines(IReadOnlyList<string> lines)
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, lines);
            File.Replace(temporary, _path, null);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task FlushDnsAsync() =>
        WindowsCommand.EnsureSuccess(await commands.RunAsync("ipconfig.exe", ["/flushdns"]));
}
