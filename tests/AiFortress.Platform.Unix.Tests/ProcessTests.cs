using System.Diagnostics;

namespace AiFortress.Platform.Unix.Tests;

public sealed class ProcFsProcessSourceTests : IDisposable
{
    private readonly ScratchRoot _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void ReadsNamesAndCommandLinesAndSkipsOtherEntries()
    {
        _scratch.Write("/proc/41/comm", "claude\n");
        _scratch.Write("/proc/41/cmdline", "claude\0--continue\0");
        _scratch.Write("/proc/42/comm", "node\n");
        _scratch.Write("/proc/42/cmdline", "node\0/usr/lib/node_modules/@anthropic-ai/claude-code/cli.js\0");
        _scratch.Write("/proc/43/comm", "kworker/0:1\n");
        _scratch.Write("/proc/43/cmdline", "");
        _scratch.Write("/proc/self/comm", "dotnet\n");
        Directory.CreateDirectory(_scratch.Path("/proc/44")); // Exited while listing.

        var processes = new ProcFsProcessSource(_scratch.Root).Enumerate().OrderBy(process => process.Pid).ToArray();

        Assert.Equal([
            new ProcessInfo(41, "claude", "claude --continue"),
            new ProcessInfo(42, "node", "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js"),
            new ProcessInfo(43, "kworker/0:1", "")], processes);
        Assert.True(ServiceCatalog.Claude.MatchesProcess!(processes[0].Name, processes[0].CommandLine));
        Assert.True(ServiceCatalog.Claude.MatchesProcess!(processes[1].Name, processes[1].CommandLine));
    }

    [Fact]
    public void TheRealProcListIncludesThisProcess()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var self = new ProcFsProcessSource(UnixRoot.System).Enumerate().Single(process => process.Pid == Environment.ProcessId);
        Assert.Equal(Process.GetCurrentProcess().ProcessName, self.Name);
        Assert.Equal(Environment.ProcessPath, self.ExecutablePath);
    }
}

public sealed class SignalTerminatorTests
{
    private static Process Start(string script) =>
        Process.Start(new ProcessStartInfo("/bin/sh", ["-c", script]) { UseShellExecute = false })!;

    [Fact]
    public void AProcessIsAskedToExit()
    {
        using var child = Start("exec sleep 30");
        var watch = Stopwatch.StartNew();
        Assert.True(new SignalTerminator(TimeSpan.FromSeconds(5)).TryTerminate(child.Id));
        Assert.True(child.WaitForExit(5000));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), "SIGTERM should end sleep without waiting for SIGKILL");
    }

    [Fact]
    public void AProcessIgnoringSigtermIsKilledAfterTheGracePeriod()
    {
        using var child = Start("trap '' TERM; while :; do sleep 1; done");
        Thread.Sleep(200); // Let the shell install its trap.
        Assert.True(new SignalTerminator(TimeSpan.FromMilliseconds(300)).TryTerminate(child.Id));
        Assert.True(child.WaitForExit(5000));
    }

    [Fact]
    public void AProcessThatAlreadyExitedIsNotCounted()
    {
        using var child = Start("exit 0");
        child.WaitForExit();
        Assert.False(new SignalTerminator().TryTerminate(child.Id));
    }

    [Fact]
    public void InitAndInvalidIdsAreNeverSignalled()
    {
        Assert.False(new SignalTerminator().TryTerminate(1));
        Assert.False(new SignalTerminator().TryTerminate(0));
        Assert.False(new SignalTerminator().TryTerminate(-1));
    }
}

public sealed class LinuxProtectionTests
{
    [Theory]
    [InlineData(new[] { "nft", "iptables" }, typeof(NftablesFirewall))]
    [InlineData(new[] { "iptables" }, typeof(IptablesFirewall))]
    [InlineData(new string[0], typeof(MissingFirewall))]
    public void TheFirewallFollowsTheInstalledTools(string[] installed, Type expected)
    {
        var (platform, _) = LinuxProtection.Create(UnixRoot.System, new DryRunCommandRunner(), new DryRunTerminator(), installed.Contains);
        Assert.IsType(expected, platform.Firewall);
    }

    [Fact]
    public async Task ADryRunAgainstAScratchRootAppliesAndLiftsEveryLayer()
    {
        using var scratch = new ScratchRoot();
        scratch.Write("/etc/hosts", "127.0.0.1 localhost\n");
        var commands = new DryRunCommandRunner((line, _) =>
            line == "nft list table inet llm_network" ? new CommandResult(1, "Error: No such file or directory") : null);
        var terminator = new DryRunTerminator();
        var (platform, _) = LinuxProtection.Create(scratch.Root, commands, terminator, name => name == "nft");
        var enforcer = new ProtectionEnforcer(ServiceCatalog.Supported, platform,
            (_, _) => Task.FromResult(new[] { System.Net.IPAddress.Parse("192.0.2.1") }));
        var log = new List<string>();
        // Closing processes depends on what is running; the process source and matcher have their own tests.
        var config = new AppConfig { KillProcesses = false };

        Assert.True(await enforcer.ReconcileAsync(config, true, (key, args) => log.Add($"{key} {string.Join(",", args)}")));
        Assert.Contains("0.0.0.0 claude.ai", File.ReadAllLines(scratch.Path("/etc/hosts")));
        Assert.True(File.Exists(scratch.Path("/etc/opt/chrome/policies/managed/llm-network.json")));
        Assert.Contains("nft -f -", commands.Commands);
        Assert.Equal(["LayerEnabled LayerFirewall", "LayerEnabled LayerHosts", "LayerEnabled LayerBrowser"], log);

        Assert.True(await enforcer.ReconcileAsync(config, false, (key, args) => log.Add($"{key} {string.Join(",", args)}")));
        Assert.Equal(["127.0.0.1 localhost"], File.ReadAllLines(scratch.Path("/etc/hosts")));
        Assert.False(Directory.Exists(scratch.Path("/etc/opt")));
        Assert.Empty(terminator.Stopped);
    }
}
