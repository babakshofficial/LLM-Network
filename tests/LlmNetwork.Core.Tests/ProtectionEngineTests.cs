using System.Net;

namespace LlmNetwork.Core.Tests;

public sealed class ProtectionEngineTests : IDisposable
{
    private const string Zone = "Pacific Standard Time";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("LlmNetwork.Engine-");
    private readonly List<(AppConfig Config, bool Block)> _enforced = [];
    private string _country = "US";
    private Func<AppConfig, bool, Action<string, object[]>, Task<bool>>? _enforceOverride;

    public void Dispose() => _directory.Delete(recursive: true);

    private string ConfigPath => Path.Combine(_directory.FullName, "config.json");

    private ProtectionEngine Create(AppConfig? saved = null, Func<string, Task>? setTimeZone = null)
    {
        new ConfigStore(ConfigPath).Save(saved ?? new AppConfig { AllowedTimezones = [Zone] });
        var http = new HttpClient(new FakeHttp(() => _country));
        return new ProtectionEngine(new ConfigStore(ConfigPath), new Checker(http, () => Zone), Enforce,
            setTimeZone ?? (_ => Task.CompletedTask));
    }

    private Task<bool> Enforce(AppConfig config, bool block, Action<string, object[]> log)
    {
        lock (_enforced)
            _enforced.Add((config, block));
        return _enforceOverride?.Invoke(config, block, log) ?? Task.FromResult(true);
    }

    private static string[] Keys(ProtectionEngine engine) => engine.Activity.Select(entry => entry.Key).ToArray();

    [Fact]
    public void StartsWaitingWithAStartedEntry()
    {
        using var engine = Create();
        Assert.Equal(["Started"], Keys(engine));
        Assert.Equal(new StatusPresentation("Waiting", StatusTone.Muted), engine.Status);
        Assert.False(engine.IsChecking);
    }

    [Fact]
    public void AnUnreadableConfigIsLoggedAtStartup()
    {
        File.WriteAllText(ConfigPath, "{");
        using var engine = new ProtectionEngine(new ConfigStore(ConfigPath), new Checker(new HttpClient(), () => Zone),
            Enforce, _ => Task.CompletedTask);
        Assert.Equal(["Started", "SettingsLoadError"], Keys(engine));
    }

    [Fact]
    public Task ConcurrentRequestsShareOneCheck() => SingleThread.Run(async () =>
    {
        using var engine = Create();
        var statusChanges = 0;
        engine.StatusChanged += () => statusChanges++;

        var first = engine.CheckNowAsync();
        Assert.True(engine.IsChecking);
        Assert.Same(first, engine.CheckNowAsync());
        await first;

        Assert.False(engine.IsChecking);
        Assert.Equal(2, statusChanges);
        Assert.Single(_enforced);
        Assert.Equal(new StatusPresentation("Matching", StatusTone.Green), engine.Status);
        Assert.Equal(["Started", "CheckCompleted"], Keys(engine));
        Assert.Equal(["US", Zone], engine.Activity[^1].Arguments);
    });

    [Fact]
    public Task AMismatchAsksForBlockingAndLogsLayerEntriesFirst() => SingleThread.Run(async () =>
    {
        _country = "DE";
        _enforceOverride = (_, _, log) =>
        {
            log("LayerEnabled", ["LayerHosts"]);
            return Task.FromResult(true);
        };
        using var engine = Create();
        await engine.CheckNowAsync();

        Assert.True(_enforced.Single().Block);
        Assert.Equal(["Started", "LayerEnabled", "CheckCompleted"], Keys(engine));
        Assert.Equal(new StatusPresentation("Mismatch", StatusTone.Red), engine.Status);
    });

    [Fact]
    public Task EnforcementProblemsNeedAttentionAndRecover() => SingleThread.Run(async () =>
    {
        _enforceOverride = (_, _, _) => Task.FromResult(false);
        using var engine = Create();
        await engine.CheckNowAsync();
        Assert.Equal("NeedsAttention", engine.Status.Key);

        _enforceOverride = (_, _, _) => throw new IOException("Simulated failure");
        await engine.CheckNowAsync();
        Assert.Equal("CheckError", engine.Activity[^1].Key);
        Assert.Equal(["Simulated failure"], engine.Activity[^1].Arguments);
        Assert.Equal(new StatusPresentation("NeedsAttention", StatusTone.Amber), engine.Status);

        _enforceOverride = null;
        await engine.CheckNowAsync();
        Assert.Equal("Matching", engine.Status.Key);
    });

    [Fact]
    public Task AnUnknownCountryIsUnverified() => SingleThread.Run(async () =>
    {
        _country = "";
        using var engine = Create();
        await engine.CheckNowAsync();
        Assert.Equal("NetworkUnknown", engine.Activity[^1].Key);
        Assert.Single(engine.Activity[^1].Arguments);
        Assert.Equal(new StatusPresentation("Unverified", StatusTone.Amber), engine.Status);
    });

    [Fact]
    public Task SavingRuleChangesRechecksAndRaisesSettingsChanged() => SingleThread.Run(async () =>
    {
        using var engine = Create();
        (AppConfig Previous, AppConfig Next)? change = null;
        engine.SettingsChanged += (previous, next) => change = (previous, next);
        var original = engine.Config;

        var next = original.Snapshot();
        next.CountryCode = "CA";
        Assert.True(engine.SaveSettings(next));

        Assert.Same(original, change?.Previous);
        Assert.Same(next, engine.Config);
        Assert.True(engine.IsChecking);
        await engine.CheckNowAsync();
        Assert.Equal("CA", _enforced.Single().Config.CountryCode);
        Assert.Equal("CA", new ConfigStore(ConfigPath).Load(out _).CountryCode);
    });

    [Theory]
    [InlineData("Language")]
    [InlineData("Interval")]
    public void SavingPresentationChangesDoesNotRecheck(string property)
    {
        using var engine = Create();
        var next = engine.Config.Snapshot();
        if (property == "Language")
            next.Language = "fa";
        else
            next.CheckIntervalSeconds = 90;
        Assert.True(engine.SaveSettings(next));
        Assert.False(engine.IsChecking);
    }

    [Fact]
    public void AFailedSaveIsLoggedAndKeepsTheCurrentSettings()
    {
        using var engine = Create();
        var current = engine.Config;
        File.Delete(ConfigPath);
        Directory.CreateDirectory(ConfigPath);

        var next = current.Snapshot();
        next.CountryCode = "FR";
        Assert.False(engine.SaveSettings(next));
        Assert.Same(current, engine.Config);
        Assert.Equal("SettingsSaveError", engine.Activity[^1].Key);
    }

    [Fact]
    public Task ChangingRulesDuringACheckRunsItAgainWithTheNewRules() => SingleThread.Run(async () =>
    {
        var release = new TaskCompletionSource();
        var calls = 0;
        _enforceOverride = async (_, _, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                await release.Task;
            return true;
        };
        using var engine = Create();
        var running = engine.CheckNowAsync();
        while (Volatile.Read(ref calls) == 0)
            await Task.Delay(5);

        var next = engine.Config.Snapshot();
        next.CountryCode = "JP";
        engine.SaveSettings(next);
        release.SetResult();
        await running;

        Assert.Equal(["US", "JP"], _enforced.Select(entry => entry.Config.CountryCode));
        Assert.Equal(new StatusPresentation("Mismatch", StatusTone.Red), engine.Status);
    });

    [Fact]
    public Task SettingTheTimeZoneLogsAndRechecks() => SingleThread.Run(async () =>
    {
        string? applied = null;
        using var engine = Create(setTimeZone: id => { applied = id; return Task.CompletedTask; });
        Assert.True(await engine.ApplyTimeZoneAsync(Zone));
        Assert.Equal(Zone, applied);
        Assert.Equal(["Started", "TimeZoneChanged", "CheckCompleted"], Keys(engine));
    });

    [Fact]
    public Task ATimeZoneFailureIsLogged() => SingleThread.Run(async () =>
    {
        using var engine = Create(setTimeZone: _ => throw new InvalidOperationException("denied"));
        Assert.False(await engine.ApplyTimeZoneAsync(Zone));
        Assert.Equal("TimeZoneError", engine.Activity[^1].Key);
        Assert.Empty(_enforced);
    });

    [Fact]
    public Task ShutdownLiftsProtectionAndStopsFurtherWork() => SingleThread.Run(async () =>
    {
        using var engine = Create();
        Assert.True(await engine.ShutdownAsync());
        Assert.Equal([false], _enforced.Select(entry => entry.Block));

        Assert.True(engine.IsExiting);
        Assert.Same(Task.CompletedTask, engine.CheckNowAsync());
        Assert.False(engine.SaveSettings(engine.Config.Snapshot()));
        Assert.True(await engine.ShutdownAsync());
        Assert.Single(_enforced);
    });

    [Fact]
    public Task ShutdownReportsLayersThatCouldNotBeRemoved() => SingleThread.Run(async () =>
    {
        _enforceOverride = (_, block, log) =>
        {
            if (!block)
                log("LayerError", ["LayerFirewall", "denied"]);
            return Task.FromResult(block);
        };
        using var engine = Create();
        Assert.False(await engine.ShutdownAsync());
        Assert.Equal("LayerError", engine.Activity[^1].Key);
    });

    [Fact]
    public Task ShutdownWaitsForARunningCheck() => SingleThread.Run(async () =>
    {
        var release = new TaskCompletionSource();
        _enforceOverride = async (_, block, _) =>
        {
            if (block is false && _enforced.Count == 1)
                await release.Task;
            return true;
        };
        using var engine = Create();
        var running = engine.CheckNowAsync();
        while (_enforced.Count == 0)
            await Task.Delay(5);

        var shutdown = engine.ShutdownAsync();
        Assert.False(shutdown.IsCompleted);
        release.SetResult();
        Assert.True(await shutdown);
        Assert.True(running.IsCompleted);
        Assert.Equal(2, _enforced.Count);
        Assert.DoesNotContain("CheckCompleted", Keys(engine));
    });

    [Fact]
    public void TheActivityLogKeepsTheLatestEntries()
    {
        using var engine = Create();
        var changes = 0;
        engine.ActivityChanged += () => changes++;
        for (var i = 0; i < 100; i++)
            engine.Log("CheckError", i);

        Assert.Equal(ProtectionEngine.ActivityLimit, engine.Activity.Count);
        Assert.Equal([99], engine.Activity[^1].Arguments);
        Assert.Equal(100, changes);
    }

    [Fact]
    public void PausedProtectionShowsDisabled()
    {
        using var engine = Create(new AppConfig { ProtectionEnabled = false, AllowedTimezones = [Zone] });
        Assert.Equal(new StatusPresentation("Disabled", StatusTone.Muted), engine.Status);
    }

    private sealed class FakeHttp(Func<string> country) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = country() is { Length: > 0 } code ? $$"""{"ip":"192.0.2.14","country":"{{code}}"}""" : "{}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
