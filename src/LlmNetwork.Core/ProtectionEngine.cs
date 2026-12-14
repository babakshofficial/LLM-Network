namespace LlmNetwork;

internal enum StatusTone { Muted, Green, Amber, Red }

/// <summary>The overall state a tray icon and panel show: a localization key and its colour.</summary>
internal sealed record StatusPresentation(string Key, StatusTone Tone);

/// <summary>
/// Runs checks, applies the result through the protection layers, saves settings and keeps the activity log.
/// A front end drives it (timer ticks, button clicks) and redraws when its events fire. Events are raised on the
/// caller's synchronization context, so a UI front end can touch its controls from the handlers.
/// </summary>
internal sealed class ProtectionEngine : IDisposable
{
    public const int ActivityLimit = 60;

    private readonly ConfigStore _store;
    private readonly Checker _checker;
    private readonly Func<AppConfig, bool, Action<string, object[]>, Task<bool>> _enforce;
    private readonly Func<string, Task> _setTimeZone;
    private readonly List<ActivityEntry> _activity = [];
    private readonly CancellationTokenSource _stop = new();

    private Task? _check;
    // Set before a check starts and cleared when it ends. _check alone is not enough off a UI thread: a check can
    // finish on another thread before the task is stored, which would leave a finished task looking like a running one.
    private volatile bool _checking;
    private bool _queued;
    private bool _enforcementOk = true;
    private bool _checkFailed;

    public ProtectionEngine(ConfigStore store, Checker checker,
        Func<AppConfig, bool, Action<string, object[]>, Task<bool>> enforce, Func<string, Task> setTimeZone)
    {
        _store = store;
        _checker = checker;
        _enforce = enforce;
        _setTimeZone = setTimeZone;
        Config = store.Load(out var loadError);
        Log("Started");
        if (loadError is not null)
            Log("SettingsLoadError", loadError);
    }

    /// <summary>The activity log changed. <see cref="Activity"/> is the same live list every time.</summary>
    public event Action? ActivityChanged;

    /// <summary>A check started or finished, or settings changed: <see cref="Status"/> may differ.</summary>
    public event Action? StatusChanged;

    /// <summary>Settings were saved; raised with the previous and the new settings before any recheck starts.</summary>
    public event Action<AppConfig, AppConfig>? SettingsChanged;

    public AppConfig Config { get; private set; }
    public CheckResult? Last { get; private set; }
    public IReadOnlyList<ActivityEntry> Activity => _activity;
    public bool IsChecking => _checking;
    public bool IsExiting { get; private set; }

    public StatusPresentation Status
    {
        get
        {
            if (!Config.ProtectionEnabled)
                return new("Disabled", StatusTone.Muted);
            if (_checkFailed || !_enforcementOk)
                return new("NeedsAttention", StatusTone.Amber);
            if (Last?.ShouldBlock(Config) == true)
                return new("Mismatch", StatusTone.Red);
            if (Last?.IpState == CheckState.Ok && Last.TimeZoneState == CheckState.Ok)
                return new("Matching", StatusTone.Green);
            if (Last is not null)
                return new("Unverified", StatusTone.Amber);
            return new("Waiting", StatusTone.Muted);
        }
    }

    internal void Log(string key, params object[] arguments)
    {
        _activity.Add(new ActivityEntry(DateTimeOffset.Now, key, arguments));
        if (_activity.Count > ActivityLimit)
            _activity.RemoveAt(0);
        ActivityChanged?.Invoke();
    }

    public bool SaveSettings(AppConfig next)
    {
        if (IsExiting)
            return false;

        try
        {
            _store.Save(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log("SettingsSaveError", ex.Message);
            return false;
        }

        var previous = Config;
        bool recheck = next.CountryCode != previous.CountryCode || next.ProtectionEnabled != previous.ProtectionEnabled ||
            next.BlockFirewall != previous.BlockFirewall || next.BlockHosts != previous.BlockHosts ||
            next.BlockBrowserPolicy != previous.BlockBrowserPolicy || next.KillProcesses != previous.KillProcesses ||
            next.FailClosed != previous.FailClosed ||
            !next.AllowedTimezones.SequenceEqual(previous.AllowedTimezones, StringComparer.OrdinalIgnoreCase);
        Config = next;
        SettingsChanged?.Invoke(previous, next);
        if (recheck)
        {
            _queued = _checking;
            _ = CheckNowAsync();
        }
        return true;
    }

    /// <summary>Starts a check, or returns the one already running.</summary>
    public Task CheckNowAsync()
    {
        if (IsExiting)
            return Task.CompletedTask;

        if (_checking && _check is { } running)
            return running;

        _checking = true;
        var check = RunChecksAsync();
        _check = check;
        StatusChanged?.Invoke();
        return check;
    }

    private async Task RunChecksAsync()
    {
        // Give the UI a chance to paint before the first check.
        await Task.Yield();
        try
        {
            do
            {
                _queued = false;
                var config = Config;
                var result = await _checker.RunAsync(config, _stop.Token);
                if (_queued || IsExiting)
                    continue;

                var entries = new List<(string Key, object[] Arguments)>();
                var block = result.ShouldBlock(config);
                var enforcementOk = await Task.Run(() => _enforce(config, block,
                    (key, args) => entries.Add((key, args))));
                foreach (var entry in entries)
                    Log(entry.Key, entry.Arguments);

                if (IsExiting)
                    break;

                Last = result;
                _enforcementOk = enforcementOk;
                _checkFailed = false;
                if (result.IpState == CheckState.Unknown)
                    Log("NetworkUnknown", result.LookupFailure);
                else
                    Log("CheckCompleted", result.Country, result.TimeZone);
            } while (_queued && !IsExiting);
        }
        catch (OperationCanceledException) when (IsExiting) { }
        catch (Exception ex)
        {
            _checkFailed = true;
            Log("CheckError", ex.Message);
        }
        finally
        {
            _checking = false;
            _check = null;
            StatusChanged?.Invoke();
        }
    }

    public async Task<bool> ApplyTimeZoneAsync(string id)
    {
        try
        {
            await _setTimeZone(id);
            Log("TimeZoneChanged", id);
            if (_checking)
                _queued = true;
            await CheckNowAsync();
            return true;
        }
        catch (Exception ex)
        {
            Log("TimeZoneError", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Stops checking, waits for a running check and lifts every protection layer. Returns false when some layer
    /// could not be removed; its errors are then in the activity log. Later calls return true without doing anything.
    /// </summary>
    public async Task<bool> ShutdownAsync()
    {
        if (IsExiting)
            return true;
        IsExiting = true;
        _stop.Cancel();
        if (_check is { } check)
            await check;

        var entries = new List<(string Key, object[] Arguments)>();
        var clean = await Task.Run(() => _enforce(Config, false, (key, args) => entries.Add((key, args))));
        if (!clean)
        {
            foreach (var entry in entries)
                Log(entry.Key, entry.Arguments);
        }
        return clean;
    }

    public void Dispose() => _stop.Dispose();
}
