using System.Net.Sockets;

namespace AiFortress.Daemon.Tests;

public sealed class DaemonOptionsTests
{
    [Theory]
    [InlineData(new string[0], false, false, null, null)]
    [InlineData(new[] { "--remove-protection" }, true, false, null, null)]
    [InlineData(new[] { "--dry-run", "--root", "/tmp/x", "--socket", "/tmp/s" }, false, true, "/tmp/x", "/tmp/s")]
    public void ParsesValidArguments(string[] args, bool remove, bool dryRun, string? root, string? socket) =>
        Assert.Equal(new DaemonOptions(remove, dryRun, root, socket), DaemonOptions.Parse(args));

    [Theory]
    [InlineData("--root /tmp/x")]
    [InlineData("--socket")]
    [InlineData("--verbose")]
    public void RejectsInvalidArguments(string args) => Assert.Null(DaemonOptions.Parse(args.Split(' ')));
}

public sealed class EngineThreadTests
{
    [Fact]
    public async Task WorkAndItsContinuationsRunOnOneThread()
    {
        using var thread = new EngineThread(_ => { });
        var threads = await thread.InvokeAsync(async () =>
        {
            var before = Environment.CurrentManagedThreadId;
            await Task.Delay(10);
            await Task.Yield();
            return (before, after: Environment.CurrentManagedThreadId, current: thread.IsCurrent);
        });
        Assert.Equal(threads.before, threads.after);
        Assert.True(threads.current);
    }

    [Fact]
    public async Task FailuresReachTheCallerAndTheThreadKeepsWorking()
    {
        using var thread = new EngineThread(_ => { });
        await Assert.ThrowsAsync<InvalidOperationException>(() => thread.InvokeAsync<int>(() => throw new InvalidOperationException()));
        Assert.Equal(2, await thread.InvokeAsync(() => Task.FromResult(2)));
    }
}

public sealed class AdministratorPolicyTests
{
    [Theory]
    [InlineData("babak adm cdrom sudo dip plugdev", true)]
    [InlineData("alice wheel", true)]
    [InlineData("staff everyone admin", true)]
    [InlineData("bob users", false)]
    [InlineData("sudoers-lookalike", false)]
    public async Task AdministratorGroupsMayModify(string groups, bool expected)
    {
        var commands = new DryRunCommandRunner((_, _) => new CommandResult(0, groups, groups + "\n"));
        Assert.Equal(expected, await new AdministratorPolicy(commands).CanModifyAsync(1000));
        Assert.Equal(["id -Gn 1000"], commands.Commands);
    }

    [Fact]
    public async Task RootMayAlwaysModify()
    {
        var commands = new DryRunCommandRunner();
        Assert.True(await new AdministratorPolicy(commands).CanModifyAsync(0));
        Assert.Empty(commands.Commands);
    }

    [Fact]
    public async Task AnUnknownUserMayNot()
    {
        var commands = new DryRunCommandRunner((_, _) => new CommandResult(1, "id: '4242': no such user"));
        Assert.False(await new AdministratorPolicy(commands).CanModifyAsync(4242));
    }
}

public sealed class PeerCredentialsTests
{
    [Fact]
    public async Task TheKernelReportsTheConnectingUser()
    {
        var path = Path.Combine(Path.GetTempPath(), $"af-{Guid.NewGuid():N}.sock"[..16]);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(new UnixDomainSocketEndPoint(path));
            using var accepted = await listener.AcceptAsync();

            var expected = await new UnixCommandRunner().RunAsync("id", ["-u"]);
            Assert.Equal(uint.Parse(expected.Output.Trim()), PeerCredentials.GetUserId(accepted));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public sealed class DryRunRootTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("AiFortress.DryRun-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void ADryRunSeesTheRealHostsFileAndTimeZone()
    {
        if (!File.Exists("/etc/hosts") || new FileInfo("/etc/localtime").LinkTarget is not { } zone)
            return;
        var root = new UnixRoot(_root.FullName);
        Program.PrepareDryRunRoot(root);
        Program.PrepareDryRunRoot(root); // A second run keeps what is there.

        Assert.Equal(File.ReadAllText("/etc/hosts"), File.ReadAllText(root.Map("/etc/hosts")));
        Assert.Equal(zone, new FileInfo(root.Map("/etc/localtime")).LinkTarget);
        var service = new LinuxTimeZoneService(new DryRunCommandRunner(), root, _ => false);
        Assert.True(TimeZoneInfo.TryConvertIanaIdToWindowsId(service.CurrentId(), out _), service.CurrentId());
    }
}
