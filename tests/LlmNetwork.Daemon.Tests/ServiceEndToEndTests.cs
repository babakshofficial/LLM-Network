using System.Net;

namespace LlmNetwork.Daemon.Tests;

/// <summary>
/// The real host, server and client over a real socket. Protection runs against a scratch root with recorded system
/// commands, and IP lookups are faked, so nothing outside the scratch directory changes and nothing leaves the machine.
/// </summary>
public sealed class ServiceEndToEndTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("LlmNetwork.Service-");
    private readonly string _socket = Path.Combine(Path.GetTempPath(), $"af-{Guid.NewGuid():N}"[..12] + ".sock");
    private readonly DryRunCommandRunner _commands = new((line, _) =>
        line == "nft list table inet llm_network" ? new CommandResult(1, "Error: No such file or directory") : null);
    private string _country = "US";
    private bool _administrator = true;
    private DaemonHost _host = null!;
    private DaemonServer _server = null!;
    private HttpClient _http = null!;

    private string HostsPath => Path.Combine(_root.FullName, "etc/hosts");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(HostsPath)!);
        File.WriteAllText(HostsPath, "127.0.0.1 localhost\n");
        var root = new UnixRoot(_root.FullName);
        var (platform, timeZone) = LinuxProtection.Create(root, _commands, new DryRunTerminator(), name => name == "nft");
        var enforcer = new ProtectionEnforcer(ServiceCatalog.Supported, platform,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.1") }));
        _http = new HttpClient(new FakeHttp(() => _country));
        var store = new ConfigStore(root.Map("/etc/llm-network/config.json"));
        store.Save(new AppConfig { CountryCode = "US", KillProcesses = false });
        _host = new DaemonHost(store, new Checker(_http, () => "America/Los_Angeles"), enforcer, timeZone,
            ServiceCatalog.Supported, _ => { });
        _server = new DaemonServer(_host, _socket, _ => Task.FromResult(_administrator));
        _server.Start();
        await _host.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        await _host.StopAsync();
        _host.Dispose();
        _http.Dispose();
        _root.Delete(recursive: true);
    }

    private static async Task<DaemonState> WaitFor(DaemonClient client, Func<DaemonState, bool> condition)
    {
        var reached = new TaskCompletionSource<DaemonState>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check(DaemonState state)
        {
            if (condition(state))
                reached.TrySetResult(state);
        }
        client.StateChanged += Check;
        try
        {
            Check((await client.GetStateAsync()).State!);
            return await reached.Task.WaitAsync(Timeout);
        }
        finally
        {
            client.StateChanged -= Check;
        }
    }

    [Fact]
    public async Task TheFirstCheckRunsShortlyAfterStartAndIsPushedToSubscribers()
    {
        await using var client = await DaemonClient.ConnectAsync(_socket);
        var subscribed = await client.SubscribeAsync();
        Assert.True(subscribed.Ok);
        Assert.True(subscribed.State!.CanModify);
        Assert.Equal(["Claude"], subscribed.State.Services);
        Assert.Contains(subscribed.State.TimeZones, zone => zone.Id == "America/Los_Angeles");

        var state = await WaitFor(client, state => state.Last is not null && !state.Checking);
        Assert.True(state.Running);
        Assert.Equal(("Matching", StatusTone.Green), (state.StatusKey, state.Tone));
        Assert.Equal("America/Los_Angeles", state.Last!.TimeZone);
        Assert.Equal(CheckState.Ok, state.Last.TimeZoneState);
        Assert.Contains(state.Activity, entry => entry.Key == "CheckCompleted" && entry.Arguments.SequenceEqual(["US", "America/Los_Angeles"]));
        Assert.Equal("127.0.0.1 localhost\n", File.ReadAllText(HostsPath));
    }

    [Fact]
    public async Task AMismatchBlocksAndExitLiftsTheBlockUntilResumed()
    {
        await using var client = await DaemonClient.ConnectAsync(_socket);
        await client.SubscribeAsync();
        await WaitFor(client, state => state.Last is not null && !state.Checking);

        _country = "DE";
        Assert.True((await client.CheckNowAsync()).Ok);
        var blocked = await WaitFor(client, state => state.StatusKey == "Mismatch" && !state.Checking);
        Assert.Equal(StatusTone.Red, blocked.Tone);
        Assert.Contains("0.0.0.0 claude.ai", File.ReadAllLines(HostsPath));
        Assert.Contains("nft -f -", _commands.Commands);
        Assert.True(File.Exists(Path.Combine(_root.FullName, "etc/opt/chrome/policies/managed/llm-network.json")));

        var exit = await client.ShutdownAsync();
        Assert.True(exit.Ok);
        Assert.True(exit.Result);
        Assert.False(exit.State!.Running);
        Assert.Equal("127.0.0.1 localhost\n", File.ReadAllText(HostsPath));
        Assert.False(Directory.Exists(Path.Combine(_root.FullName, "etc/opt")));

        var check = await client.CheckNowAsync();
        Assert.False(check.Ok);
        Assert.Equal("Stopped", check.Error);

        var resumed = await client.ResumeAsync();
        Assert.True(resumed.State!.Running);
        await WaitFor(client, state => state.Running && state.StatusKey == "Mismatch" && !state.Checking);
        Assert.Contains("0.0.0.0 claude.ai", File.ReadAllLines(HostsPath));
    }

    [Fact]
    public async Task SavedSettingsAreNormalizedAndPersisted()
    {
        await using var client = await DaemonClient.ConnectAsync(_socket);
        var config = (await client.GetStateAsync()).State!.Config;
        config.CountryCode = "ca";
        config.CheckIntervalSeconds = 1;
        config.AllowedTimezones = [];

        var saved = await client.SaveSettingsAsync(config);
        Assert.True(saved.Result);
        Assert.Equal("CA", saved.State!.Config.CountryCode);
        Assert.Equal(AppConfig.MinimumInterval, saved.State.Config.CheckIntervalSeconds);
        Assert.Equal(AppConfig.DefaultTimeZones("CA"), saved.State.Config.AllowedTimezones);
        Assert.Contains(saved.State.TimeZones, zone => zone.Id == "America/Toronto");

        var stored = new ConfigStore(Path.Combine(_root.FullName, "etc/llm-network/config.json")).Load(out _);
        Assert.Equal("CA", stored.CountryCode);
    }

    [Fact]
    public async Task UsersOutsideTheAdministratorGroupsCanOnlyWatch()
    {
        _administrator = false;
        await using var watcher = await DaemonClient.ConnectAsync(_socket);

        var state = await watcher.GetStateAsync();
        Assert.True(state.Ok);
        Assert.False(state.State!.CanModify);
        Assert.True((await watcher.SubscribeAsync()).Ok);

        foreach (var attempt in new[] { watcher.CheckNowAsync(), watcher.ShutdownAsync(), watcher.ResumeAsync(),
                     watcher.SetTimeZoneAsync("UTC"), watcher.SaveSettingsAsync(new AppConfig { ProtectionEnabled = false }) })
        {
            var response = await attempt;
            Assert.False(response.Ok);
            Assert.Equal(DaemonProtocol.NotAuthorized, response.Error);
        }
        Assert.True((await watcher.GetStateAsync()).State!.Config.ProtectionEnabled);
    }

    [Fact]
    public async Task MalformedAndUnknownRequestsAreRejectedWithoutDroppingTheConnection()
    {
        await using var client = await DaemonClient.ConnectAsync(_socket);
        var unknown = await client.SendAsync(new DaemonRequest(0, "reboot"));
        Assert.False(unknown.Ok);
        Assert.Equal("UnknownCommand", unknown.Error);
        var missing = await client.SendAsync(new DaemonRequest(0, DaemonProtocol.SetTimeZone));
        Assert.Equal("MissingTimeZone", missing.Error);
        Assert.True((await client.GetStateAsync()).Ok);
    }

    [Fact]
    public async Task StoppingTheServiceLiftsProtection()
    {
        await using var client = await DaemonClient.ConnectAsync(_socket);
        await client.SubscribeAsync();
        await WaitFor(client, state => state.Last is not null && !state.Checking);
        _country = "DE";
        await client.CheckNowAsync();
        await WaitFor(client, state => state.StatusKey == "Mismatch" && !state.Checking);
        Assert.Contains("0.0.0.0 claude.ai", File.ReadAllLines(HostsPath));

        Assert.True(await _host.StopAsync());
        Assert.Equal("127.0.0.1 localhost\n", File.ReadAllText(HostsPath));
    }

    private sealed class FakeHttp(Func<string> country) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"ip":"192.0.2.14","country":"{{country()}}"}""")
            });
    }
}
