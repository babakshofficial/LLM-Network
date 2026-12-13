namespace AiFortress;

/// <summary>
/// Runs the shared engine the way the Windows tray app does: a first check shortly after start, then one every
/// check interval. Exit from a tray lifts protection and leaves the service idle until a tray resumes it; stopping the
/// service lifts protection too. All engine work happens on one <see cref="EngineThread"/>.
/// </summary>
internal sealed class DaemonHost : IDisposable
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMilliseconds(150);

    private readonly ConfigStore _store;
    private readonly Checker _checker;
    private readonly ProtectionEnforcer _enforcer;
    private readonly ITimeZoneService _timeZone;
    private readonly string[] _services;
    private readonly Action<string> _journal;
    private readonly EngineThread _thread;
    private readonly CancellationTokenSource _stop = new();

    private ProtectionEngine? _engine;
    private ProtectionEngine? _idleEngine;
    private CancellationTokenSource _wake = new();
    private TimeSpan? _nextDelay;
    private Task _loop = Task.CompletedTask;

    public DaemonHost(ConfigStore store, Checker checker, ProtectionEnforcer enforcer, ITimeZoneService timeZone,
        IReadOnlyList<ServiceProfile> profiles, Action<string> journal)
    {
        _store = store;
        _checker = checker;
        _enforcer = enforcer;
        _timeZone = timeZone;
        _services = profiles.Select(profile => profile.Name).ToArray();
        _journal = journal;
        _thread = new EngineThread(ex => journal($"Unexpected error: {ex}"));
    }

    /// <summary>The state changed. Raised on the engine thread with a snapshot that has CanModify unset.</summary>
    public event Action<DaemonState>? StateChanged;

    public Task StartAsync() => _thread.InvokeAsync(() =>
    {
        StartEngine();
        _loop = CheckLoopAsync();
        return Task.CompletedTask;
    });

    public Task<DaemonState> GetStateAsync() => _thread.InvokeAsync(() => Task.FromResult(Snapshot()));

    /// <summary>Runs a request on the engine thread. Authorization is the caller's job.</summary>
    public Task<DaemonResponse> HandleAsync(DaemonRequest request) => _thread.InvokeAsync(async () =>
    {
        var result = true;
        switch (request.Command)
        {
            case DaemonProtocol.GetState or DaemonProtocol.Subscribe:
                break;
            case DaemonProtocol.CheckNow:
                if (_engine is null)
                    return Fail(request, "Stopped");
                _ = _engine.CheckNowAsync();
                break;
            case DaemonProtocol.SaveSettings:
                if (_engine is null)
                    return Fail(request, "Stopped");
                if (request.Config is not { } config)
                    return Fail(request, "MissingConfig");
                config.Normalize();
                result = _engine.SaveSettings(config);
                break;
            case DaemonProtocol.SetTimeZone:
                if (_engine is null)
                    return Fail(request, "Stopped");
                if (string.IsNullOrWhiteSpace(request.TimeZone))
                    return Fail(request, "MissingTimeZone");
                result = await _engine.ApplyTimeZoneAsync(request.TimeZone);
                break;
            case DaemonProtocol.Shutdown:
                result = await StopEngineAsync();
                break;
            case DaemonProtocol.Resume:
                if (_engine is null)
                    StartEngine();
                break;
            default:
                return Fail(request, "UnknownCommand");
        }
        return new DaemonResponse(request.Id, true, Result: result, State: Snapshot());
    });

    /// <summary>Stops checking and lifts protection. Returns false when some layer could not be removed.</summary>
    public async Task<bool> StopAsync()
    {
        var clean = await _thread.InvokeAsync(StopEngineAsync);
        _stop.Cancel();
        await _thread.InvokeAsync(() => _loop);
        return clean;
    }

    private void StartEngine()
    {
        _idleEngine?.Dispose();
        _idleEngine = null;
        var engine = new ProtectionEngine(_store, _checker, _enforcer.ReconcileAsync, _timeZone.SetAsync);
        engine.ActivityChanged += () =>
        {
            _journal(engine.Activity[^1].Text(Localization.ForLanguage("en")));
            Publish();
        };
        engine.StatusChanged += Publish;
        engine.SettingsChanged += (previous, next) =>
        {
            // Like the Windows timer, a new interval takes effect at once.
            if (previous.CheckIntervalSeconds != next.CheckIntervalSeconds)
                Wake(Interval());
            Publish();
        };
        _engine = engine;
        foreach (var entry in engine.Activity)
            _journal(entry.Text(Localization.ForLanguage("en")));
        Wake(FirstCheckDelay);
        Publish();
    }

    private async Task<bool> StopEngineAsync()
    {
        if (_engine is not { } engine)
            return true;
        var clean = await engine.ShutdownAsync();
        _engine = null;
        _idleEngine = engine; // Keep its settings and activity to show while idle.
        Publish();
        return clean;
    }

    private async Task CheckLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            var delay = _nextDelay ?? Interval();
            _nextDelay = null;
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, _wake.Token);
            try
            {
                await Task.Delay(delay, wait.Token);
                _ = _engine?.CheckNowAsync(); // Idle: nothing to check until a tray resumes protection.
            }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                // Woken by a resume or a new interval: wait again with the delay it set.
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private TimeSpan Interval() =>
        TimeSpan.FromSeconds((_engine ?? _idleEngine)?.Config.CheckIntervalSeconds ?? AppConfig.MinimumInterval);

    /// <summary>Restarts the wait before the next check with <paramref name="next"/>.</summary>
    private void Wake(TimeSpan next)
    {
        _nextDelay = next;
        var previous = _wake;
        _wake = new CancellationTokenSource();
        previous.Cancel();
        previous.Dispose();
    }

    private void Publish() => StateChanged?.Invoke(Snapshot());

    private DaemonState Snapshot()
    {
        var engine = _engine ?? _idleEngine;
        if (engine is null)
            return new DaemonState(false, false, false, "Waiting", StatusTone.Muted, new AppConfig(), null, [], [], _services);
        var config = engine.Config;
        var status = _engine is null ? new StatusPresentation("Disabled", StatusTone.Muted) : engine.Status;
        return new DaemonState(
            Running: _engine is not null,
            Checking: engine.IsChecking,
            CanModify: false,
            StatusKey: status.Key,
            Tone: status.Tone,
            Config: config.Snapshot(),
            Last: engine.Last,
            Activity: engine.Activity.Select(ActivityRecord.From).ToArray(),
            TimeZones: _timeZone.Offer(config.AllowedTimezones, config.CountryCode),
            Services: _services);
    }

    private static DaemonResponse Fail(DaemonRequest request, string error) => new(request.Id, false, error);

    public void Dispose()
    {
        _thread.Dispose();
        _engine?.Dispose();
        _idleEngine?.Dispose();
        _wake.Dispose();
        _stop.Dispose();
    }
}
