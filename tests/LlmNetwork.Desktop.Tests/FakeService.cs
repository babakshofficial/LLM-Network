namespace LlmNetwork.Desktop.Tests;

/// <summary>An in-memory service: answers requests like the real one and records what it was asked.</summary>
internal sealed class FakeService : IDaemonClient
{
    public List<string> Requests { get; } = [];
    public DaemonState State { get; set; } = Create();
    public bool SaveResult { get; set; } = true;
    public bool TimeZoneResult { get; set; } = true;
    public bool CleanShutdown { get; set; } = true;
    public bool Disposed { get; private set; }

    public event Action<DaemonState>? StateChanged;
    public event Action? Disconnected;

    /// <summary>A state as the service sends it; like the service, settings are normalized first.</summary>
    public static DaemonState Create(bool running = true, bool canModify = true, AppConfig? config = null, CheckResult? last = null)
    {
        config ??= new AppConfig();
        config.Normalize();
        return Build(running, canModify, config, last);
    }

    private static DaemonState Build(bool running, bool canModify, AppConfig config, CheckResult? last) =>
        new(running, false, canModify, last is null ? "Waiting" : "Matching", last is null ? StatusTone.Muted : StatusTone.Green,
            config, last, [new ActivityRecord(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), "Started", [])],
            [new TimeZoneOption("America/New_York", "America/New_York"), new TimeZoneOption("America/Chicago", "America/Chicago")],
            ["Claude"]);

    public void Push(DaemonState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    public void Drop() => Disconnected?.Invoke();

    private Task<DaemonResponse> Reply(string request, bool ok = true, string? error = null, bool result = true)
    {
        Requests.Add(request);
        if (!ok)
            return Task.FromResult(new DaemonResponse(1, false, error, State: State));
        return Task.FromResult(new DaemonResponse(1, true, Result: result, State: State));
    }

    private bool Allowed => State.CanModify;

    public Task<DaemonResponse> GetStateAsync() => Reply("state");
    public Task<DaemonResponse> SubscribeAsync() => Reply("subscribe");
    public Task<DaemonResponse> CheckNowAsync() => Allowed ? Reply("check") : Reply("check", false, DaemonProtocol.NotAuthorized);

    public Task<DaemonResponse> SaveSettingsAsync(AppConfig config)
    {
        if (!Allowed)
            return Reply("save", false, DaemonProtocol.NotAuthorized);
        if (SaveResult)
            State = State with { Config = config };
        return Reply($"save {config.CountryCode} {string.Join("|", config.AllowedTimezones)}", result: SaveResult);
    }

    public Task<DaemonResponse> SetTimeZoneAsync(string id) => Reply($"set-time-zone {id}", result: TimeZoneResult);

    public Task<DaemonResponse> ShutdownAsync()
    {
        State = State with { Running = false };
        return Reply("shutdown", result: CleanShutdown);
    }

    public Task<DaemonResponse> ResumeAsync()
    {
        State = State with { Running = true };
        return Reply("resume");
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
