using System.ComponentModel;
using System.Net;

namespace AiFortress.Platform.Windows.Tests;

public sealed class NetshFirewallTests
{
    private const string Prefix = "netsh.exe advfirewall firewall ";

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, false, false)]
    [InlineData(5, false, true)]
    public async Task QueryShowsTheOutboundRule(int exitCode, bool present, bool failed)
    {
        var runner = new RecordingRunner(_ => new CommandResult(exitCode, "message"));
        var query = await new NetshFirewall(runner).QueryAsync();

        Assert.Equal([Prefix + "show rule name=ClaudeGuard-Block dir=out"], runner.Commands);
        Assert.Equal(present, query.Present);
        Assert.Equal(failed, query.Failure is Win32Exception { NativeErrorCode: 5, Message: "message" });
    }

    [Fact]
    public async Task AddCreatesAnOutboundTcpBlock()
    {
        var runner = new RecordingRunner();
        await new NetshFirewall(runner).ApplyAsync([IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")], replaceExisting: false);
        Assert.Equal([Prefix + "add rule name=ClaudeGuard-Block dir=out protocol=TCP action=block remoteip=192.0.2.1,2001:db8::1 enable=yes"],
            runner.Commands);
    }

    [Fact]
    public async Task ReplaceUpdatesTheExistingRule()
    {
        var runner = new RecordingRunner();
        await new NetshFirewall(runner).ApplyAsync([IPAddress.Parse("192.0.2.1")], replaceExisting: true);
        Assert.Equal([Prefix + "set rule name=ClaudeGuard-Block dir=out new action=block remoteip=192.0.2.1 enable=yes"], runner.Commands);
    }

    [Fact]
    public async Task RemoveDeletesTheRuleAndReportsFailures()
    {
        var runner = new RecordingRunner(_ => new CommandResult(1, "No rules match."));
        var failure = await Assert.ThrowsAsync<Win32Exception>(() => new NetshFirewall(runner).RemoveAsync());
        Assert.Equal([Prefix + "delete rule name=ClaudeGuard-Block dir=out"], runner.Commands);
        Assert.Equal("No rules match.", failure.Message);
    }
}
