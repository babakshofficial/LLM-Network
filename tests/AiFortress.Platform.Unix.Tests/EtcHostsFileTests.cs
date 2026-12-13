namespace AiFortress.Platform.Unix.Tests;

public sealed class EtcHostsFileTests : IDisposable
{
    private readonly ScratchRoot _scratch = new();
    private readonly DryRunCommandRunner _commands = new();

    public void Dispose() => _scratch.Dispose();

    private EtcHostsFile Hosts(params string[] installed) => new(_commands, _scratch.Root, installed.Contains);

    [Fact]
    public void ReplaceWritesUnixLinesKeepsTheModeAndLeavesNoTemporaryFiles()
    {
        var path = _scratch.Write("/etc/hosts", "127.0.0.1 localhost\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        var hosts = Hosts();

        hosts.ReplaceLines(["127.0.0.1 localhost", "0.0.0.0 example.invalid"]);

        Assert.Equal("127.0.0.1 localhost\n0.0.0.0 example.invalid\n", File.ReadAllText(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
        Assert.Equal(["hosts"], Directory.GetFiles(_scratch.Path("/etc")).Select(System.IO.Path.GetFileName));
        Assert.Equal(["127.0.0.1 localhost", "0.0.0.0 example.invalid"], hosts.ReadLines());
    }

    [Fact]
    public void ASymlinkedHostsFileIsUpdatedThroughTheLink()
    {
        // macOS: /etc -> /private/etc. Some distributions link /etc/hosts itself.
        var target = _scratch.Write("/private/etc/hosts", "127.0.0.1 localhost\n");
        Directory.CreateDirectory(_scratch.Path("/etc"));
        File.CreateSymbolicLink(_scratch.Path("/etc/hosts"), target);

        Hosts().ReplaceLines(["0.0.0.0 example.invalid"]);

        Assert.Equal(target, new FileInfo(_scratch.Path("/etc/hosts")).LinkTarget);
        Assert.Equal("0.0.0.0 example.invalid\n", File.ReadAllText(target));
    }

    [Fact]
    public void TheOriginalIsBackedUpOncePerSession()
    {
        _scratch.Write("/etc/hosts", "original\n");
        var hosts = Hosts();
        hosts.ReplaceLines(["first"]);
        hosts.ReplaceLines(["second"]);
        Assert.Equal("original\n", File.ReadAllText(_scratch.Path("/var/lib/llm-network/hosts.bak")));
    }

    [Fact]
    public async Task FlushClearsTheCachesThatAreInstalledAndIgnoresTheirFailures()
    {
        var commands = new DryRunCommandRunner((_, _) => new CommandResult(1, "resolved not running"));
        var hosts = new EtcHostsFile(commands, _scratch.Root, name => name is "resolvectl" or "nscd");
        await hosts.FlushDnsAsync();
        Assert.Equal(["resolvectl flush-caches", "nscd -i hosts"], commands.Commands);

        await Hosts().FlushDnsAsync();
        Assert.Empty(_commands.Commands);
    }

    [Fact]
    public async Task AScratchRootNeverRelabels()
    {
        _scratch.Write("/etc/hosts", "x\n");
        var hosts = Hosts("restorecon");
        hosts.ReplaceLines(["y"]);
        await hosts.FlushDnsAsync();
        Assert.DoesNotContain(_commands.Commands, command => command.StartsWith("restorecon"));
    }

    [Fact]
    public void WorksWithTheSharedEnforcer()
    {
        _scratch.Write("/etc/hosts", "127.0.0.1 localhost\n");
        var hosts = Hosts();
        Hosts().ReplaceLines(HostsDocument.Render(hosts.ReadLines(), enabled: true, ["example.invalid"], hosts.Markers));
        Assert.Equal(["127.0.0.1 localhost", "# >>> LLM-Network", "0.0.0.0 example.invalid", "# <<< LLM-Network"], hosts.ReadLines());
        Assert.Equal(["127.0.0.1 localhost"], HostsDocument.WithoutOwnedEntries(hosts.ReadLines(), hosts.Markers));
    }
}
