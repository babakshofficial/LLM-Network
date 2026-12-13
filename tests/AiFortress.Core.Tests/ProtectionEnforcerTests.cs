using System.Net;
using System.Net.Sockets;

namespace AiFortress.Core.Tests;

public sealed class ProtectionEnforcerTests
{
    private static readonly IPAddress Address = IPAddress.Parse("192.0.2.10");
    private static readonly ServiceProfile Site = new("Site", ["a.invalid", "b.invalid"], ["a.invalid"],
        (name, _) => name == "client.exe");

    private readonly FakePlatform _fake = new();
    private readonly List<string> _log = [];

    private ProtectionEnforcer Create(Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) =>
        new([Site], _fake.Platform, resolve ?? ((_, _) => Task.FromResult(new[] { Address })));

    private Task<bool> Reconcile(ProtectionEnforcer enforcer, bool block, AppConfig? config = null) =>
        enforcer.ReconcileAsync(config ?? new AppConfig(), block, (key, args) => _log.Add($"{key}({string.Join(",", args)})"));

    [Fact]
    public async Task BlockingAppliesEveryLayerInOrder()
    {
        _fake.ProcessList = [new(Environment.ProcessId, "client.exe", ""), new(41, "client.exe", ""), new(42, "other.exe", "")];
        Assert.True(await Reconcile(Create(), block: true));

        Assert.Equal([
            "firewall.query", "firewall.add 192.0.2.10",
            "hosts.read", "hosts.write", "hosts.flush",
            "browser.True a.invalid",
            "processes.list", "kill 41"], _fake.Calls);
        Assert.Equal(["LayerEnabled(LayerFirewall)", "LayerEnabled(LayerHosts)", "LayerEnabled(LayerBrowser)", "ProcessesClosed(1)"], _log);
        Assert.Equal(["# >>> ClaudeGuard", "0.0.0.0 a.invalid", "0.0.0.0 b.invalid", "# <<< ClaudeGuard"], _fake.HostsLines);
    }

    [Fact]
    public async Task UnblockingRemovesHostsBeforeTheFirewallAndLogsRemovals()
    {
        var enforcer = Create();
        await Reconcile(enforcer, block: true);
        _fake.Calls.Clear();
        _log.Clear();

        Assert.True(await Reconcile(enforcer, block: false));
        Assert.Equal(["hosts.read", "hosts.write", "hosts.flush", "firewall.query", "firewall.remove", "browser.False a.invalid"], _fake.Calls);
        Assert.Equal(["LayerDisabled(LayerHosts)", "LayerDisabled(LayerFirewall)", "LayerDisabled(LayerBrowser)"], _log);
        Assert.Empty(_fake.HostsLines);
    }

    [Fact]
    public async Task FirstReconcileCleansUpQuietlyAndLaterOnesDoNothing()
    {
        var enforcer = Create();
        Assert.True(await Reconcile(enforcer, block: false));
        Assert.Equal(["hosts.read", "firewall.query", "browser.False a.invalid"], _fake.Calls);
        Assert.Empty(_log);

        _fake.Calls.Clear();
        Assert.True(await Reconcile(enforcer, block: false));
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task UpdatingAnExistingRuleUsesReplace()
    {
        _fake.RulePresent = true;
        await Reconcile(Create(), block: true, new AppConfig { BlockHosts = false, BlockBrowserPolicy = false, KillProcesses = false });
        Assert.Contains("firewall.set 192.0.2.10", _fake.Calls);
    }

    [Fact]
    public async Task ResolvedAddressesAreFilteredAndDeduplicated()
    {
        IPAddress[] answer = [IPAddress.Loopback, IPAddress.IPv6Loopback, IPAddress.Any, IPAddress.IPv6Any, Address, Address,
            IPAddress.Parse("2001:db8::1")];
        await Reconcile(Create((_, _) => Task.FromResult(answer)), block: true, FirewallOnly());
        Assert.Contains("firewall.add 192.0.2.10,2001:db8::1", _fake.Calls);
    }

    [Fact]
    public async Task NoDnsAnswersWithoutARuleIsAnErrorThatIsRetried()
    {
        var enforcer = Create((_, _) => throw new SocketException());
        Assert.False(await Reconcile(enforcer, block: true, FirewallOnly()));
        Assert.Equal(["LayerError(LayerFirewall,DNS)"], _log);

        _fake.Calls.Clear();
        await Reconcile(enforcer, block: true, FirewallOnly());
        Assert.Equal(["firewall.query"], _fake.Calls);
    }

    [Fact]
    public async Task NoDnsAnswersKeepAnExistingRule()
    {
        _fake.RulePresent = true;
        Assert.True(await Reconcile(Create((_, _) => Task.FromResult(Array.Empty<IPAddress>())), block: true, FirewallOnly()));
        Assert.DoesNotContain(_fake.Calls, call => call.StartsWith("firewall.add") || call.StartsWith("firewall.set"));
        Assert.Equal(["LayerEnabled(LayerFirewall)"], _log);
    }

    [Fact]
    public async Task AFailedQueryIsReportedWhenRemovingTheRule()
    {
        _fake.QueryFailure = new InvalidOperationException("access denied");
        Assert.False(await Reconcile(Create(), block: false));
        Assert.Contains("LayerError(LayerFirewall,access denied)", _log);
    }

    [Fact]
    public async Task AFailedFlushIsRetriedEvenWhenTheFileIsAlreadyCurrent()
    {
        var enforcer = Create();
        var hostsOnly = new AppConfig { BlockFirewall = false, BlockBrowserPolicy = false, KillProcesses = false };
        _fake.FlushFailure = new IOException("flush failed");
        Assert.False(await Reconcile(enforcer, block: true, hostsOnly));
        Assert.Contains("LayerError(LayerHosts,flush failed)", _log);

        _fake.FlushFailure = null;
        _fake.Calls.Clear();
        Assert.True(await Reconcile(enforcer, block: true, hostsOnly));
        Assert.Equal(["hosts.read", "hosts.flush"], _fake.Calls);
    }

    [Fact]
    public async Task ProcessFailuresAreReportedWithoutStoppingOtherLayers()
    {
        _fake.ProcessFailure = new InvalidOperationException("wmi down");
        Assert.False(await Reconcile(Create(), block: true));
        Assert.Equal("LayerError(LayerProcesses,wmi down)", _log[^1]);
        Assert.Contains("LayerEnabled(LayerBrowser)", _log);
    }

    [Fact]
    public async Task ProcessesThatAlreadyExitedAreNotCounted()
    {
        _fake.ProcessList = [new(41, "client.exe", "")];
        _fake.TerminateResult = false;
        await Reconcile(Create(), block: true);
        Assert.Contains("kill 41", _fake.Calls);
        Assert.DoesNotContain(_log, entry => entry.StartsWith("ProcessesClosed"));
    }

    [Fact]
    public async Task DisabledLayersAreLiftedWhileBlocking()
    {
        var enforcer = Create();
        await Reconcile(enforcer, block: true);
        _fake.Calls.Clear();
        _log.Clear();

        await Reconcile(enforcer, block: true, new AppConfig { BlockFirewall = false, KillProcesses = false });
        Assert.Equal(["firewall.query", "firewall.remove"], _fake.Calls);
        Assert.Equal(["LayerDisabled(LayerFirewall)"], _log);
    }

    [Fact]
    public async Task APlatformCanKeepTheBrowserLayerOffUntilASettingAllowsIt()
    {
        var gated = new ProtectionEnforcer([Site], _fake.Platform with { BrowserLayerAllowed = config => config.MacBrowserPolicy },
            (_, _) => Task.FromResult(new[] { Address }));
        await gated.ReconcileAsync(new AppConfig(), true, (_, _) => { });
        Assert.Contains("browser.False a.invalid", _fake.Calls);
        Assert.DoesNotContain("browser.True a.invalid", _fake.Calls);

        _fake.Calls.Clear();
        await gated.ReconcileAsync(new AppConfig { MacBrowserPolicy = true }, true, (_, _) => { });
        Assert.Contains("browser.True a.invalid", _fake.Calls);
    }

    [Fact]
    public void ProfilesWithoutAProcessMatcherNeverMatch()
    {
        var siteOnly = new ProtectionEnforcer([new ServiceProfile("Site only", ["x.invalid"], ["x.invalid"])], _fake.Platform);
        Assert.False(siteOnly.IsTargetProcess("client.exe", ""));
        Assert.True(Create().IsTargetProcess("client.exe", ""));
    }

    private static AppConfig FirewallOnly() =>
        new() { BlockHosts = false, BlockBrowserPolicy = false, KillProcesses = false };

    private sealed class FakePlatform : IFirewallController, IHostsFileController, IBrowserPolicyController,
        IProcessSource, IProcessTerminator
    {
        public List<string> Calls { get; } = [];
        public List<string> HostsLines { get; private set; } = [];
        public bool RulePresent { get; set; }
        public Exception? QueryFailure { get; set; }
        public Exception? FlushFailure { get; set; }
        public Exception? ProcessFailure { get; set; }
        public List<ProcessInfo> ProcessList { get; set; } = [];
        public bool TerminateResult { get; set; } = true;
        public ProtectionPlatform Platform => new(this, this, this, this, this);
        public HostsMarkers Markers => HostsMarkers.Windows;

        public Task<FirewallQuery> QueryAsync()
        {
            Calls.Add("firewall.query");
            return Task.FromResult(new FirewallQuery(RulePresent, QueryFailure));
        }

        public Task ApplyAsync(IReadOnlyList<IPAddress> addresses, bool replaceExisting)
        {
            Calls.Add($"firewall.{(replaceExisting ? "set" : "add")} {string.Join<IPAddress>(",", addresses)}");
            RulePresent = true;
            return Task.CompletedTask;
        }

        public Task RemoveAsync()
        {
            Calls.Add("firewall.remove");
            RulePresent = false;
            return Task.CompletedTask;
        }

        public string[] ReadLines()
        {
            Calls.Add("hosts.read");
            return [.. HostsLines];
        }

        public void ReplaceLines(IReadOnlyList<string> lines)
        {
            Calls.Add("hosts.write");
            HostsLines = [.. lines];
        }

        public Task FlushDnsAsync()
        {
            Calls.Add("hosts.flush");
            return FlushFailure is null ? Task.CompletedTask : Task.FromException(FlushFailure);
        }

        public Task UpdateAsync(bool enabled, IReadOnlyList<string> entries)
        {
            Calls.Add($"browser.{enabled} {string.Join(",", entries)}");
            return Task.CompletedTask;
        }

        public IEnumerable<ProcessInfo> Enumerate()
        {
            Calls.Add("processes.list");
            if (ProcessFailure is not null)
                throw ProcessFailure;
            return ProcessList;
        }

        public bool TryTerminate(int pid)
        {
            Calls.Add($"kill {pid}");
            return TerminateResult;
        }
    }
}
