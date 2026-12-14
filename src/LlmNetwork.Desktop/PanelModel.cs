using System.Net.Sockets;

namespace LlmNetwork;

/// <summary>
/// What the Linux/macOS tray and panel show and do, without any UI types. It mirrors the Windows tray and panel:
/// the same status keys, notices and settings rules, with the work done by the background service. The model keeps
/// reconnecting while the service is unavailable. <see cref="Changed"/> is raised on the thread <c>post</c> runs on.
/// </summary>
internal sealed class PanelModel : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<IDaemonClient>> _connect;
    private readonly Func<string, bool> _isKnownZone;
    private readonly Action<Action> _post;
    private readonly TimeSpan _retryDelay;
    private readonly CancellationTokenSource _stop = new();
    private IDaemonClient? _client;
    private Task _run = Task.CompletedTask;

    /// <param name="connect">Opens a connection to the service.</param>
    /// <param name="isKnownZone">Whether a time zone ID typed into the allowed list exists on this system.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    public PanelModel(Func<CancellationToken, Task<IDaemonClient>> connect, Func<string, bool> isKnownZone,
        Action<Action> post, TimeSpan? retryDelay = null)
    {
        _connect = connect;
        _isKnownZone = isKnownZone;
        _post = post;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(2);
    }

    public event Action? Changed;

    public DaemonState? State { get; private set; }
    public bool Connected => State is not null;
    public bool Running => State?.Running == true;
    public bool CanModify => State is { CanModify: true, Running: true };
    public bool Checking => State?.Checking == true;
    public bool ChangingZone { get; private set; }
    public string? NoticeKey { get; private set; }
    public StatusTone NoticeTone { get; private set; }
    public AppConfig Config => State?.Config ?? new AppConfig();
    public Localization Language => Localization.ForLanguage(Config.Language);

    /// <summary>The overall state: the service's status, or why there is none.</summary>
    public StatusPresentation Status => State switch
    {
        null => new("ServiceUnavailable", StatusTone.Amber),
        { Running: false } => new("ServiceStopped", StatusTone.Muted),
        _ => new(State.StatusKey, State.Tone)
    };

    public string Tooltip
    {
        get
        {
            var tip = $"{Product.Name} · {Language[Status.Key]}";
            return tip[..Math.Min(tip.Length, 63)];
        }
    }

    // The overview card texts, as the Windows panel words them.
    public string ProtectionText => Language[Running && Config.ProtectionEnabled ? "ProtectionActive" : "Disabled"];
    public string SummaryText => Language[Checking ? "Checking" : Status.Key == "Disabled" ? "ResumeProtection" : Status.Key];
    public string IpText => State?.Last is { Ip.Length: > 0 } last ? $"{last.Ip}  ·  {last.Country}" : "—";
    public string ZoneText => State?.Last is { TimeZone.Length: > 0 } last ? last.TimeZone : "—";
    public (string Key, StatusTone Tone) IpState => Describe(State?.Last?.IpState);
    public (string Key, StatusTone Tone) ZoneState => Describe(State?.Last?.TimeZoneState);

    public IReadOnlyList<string> ActivityLines =>
        State?.Activity.Select(record => record.ToEntry().Text(Language)).ToArray() ?? [];

    public IReadOnlyList<TimeZoneOption> TimeZones => State?.TimeZones ?? [];
    public IReadOnlyList<string> Services => State?.Services ?? [];

    /// <summary>Connects and keeps the connection. With <paramref name="resume"/>, a stopped service is resumed once.</summary>
    public void Start(bool resume) => _run = RunAsync(resume);

    private async Task RunAsync(bool resume)
    {
        while (!_stop.IsCancellationRequested)
        {
            IDaemonClient client;
            try
            {
                client = await _connect(_stop.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException)
            {
                await DelayAsync();
                continue;
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            client.StateChanged += state => _post(() => Apply(state));
            client.Disconnected += () => closed.TrySetResult();
            try
            {
                var subscribed = await client.SubscribeAsync();
                _client = client;
                Apply(subscribed.State);
                if (resume && subscribed.State is { Running: false, CanModify: true })
                    Apply((await client.ResumeAsync()).State);
                resume = false;
                await closed.Task.WaitAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            finally
            {
                _client = null;
                State = null;
                await client.DisposeAsync();
                Changed?.Invoke();
            }
            await DelayAsync();
        }
    }

    private async Task DelayAsync()
    {
        try { await Task.Delay(_retryDelay, _stop.Token); }
        catch (OperationCanceledException) { }
    }

    public Task CheckNowAsync() => SendAsync(client => client.CheckNowAsync());

    public Task ToggleProtectionAsync() => ChangeAsync(config => config.ProtectionEnabled = !config.ProtectionEnabled);

    public Task SetLanguageAsync(string code) => ChangeAsync(config => config.Language = code);

    public Task SetIntervalAsync(int seconds) =>
        ChangeAsync(config => config.CheckIntervalSeconds = Math.Clamp(seconds, AppConfig.MinimumInterval, AppConfig.MaximumInterval));

    public Task SetCountryAsync(string code) => ChangeAsync(config =>
    {
        config.CountryCode = code;
        config.AllowedTimezones = [.. AppConfig.DefaultTimeZones(code)];
    });

    public Task SetOptionAsync(Action<AppConfig> edit) => ChangeAsync(edit);

    /// <summary>Saves the allowed list, provided every ID names a zone this system knows.</summary>
    public Task SaveZonesAsync(IEnumerable<string?> lines)
    {
        var proposed = AppConfig.ParseTimezones(lines);
        if (proposed.Count == 0 || !proposed.All(_isKnownZone))
        {
            SetNotice("UnknownZoneIds", StatusTone.Red);
            return Task.CompletedTask;
        }
        return ChangeAsync(config => config.AllowedTimezones = proposed);
    }

    public bool HasZoneEdits(IEnumerable<string?> lines) =>
        !AppConfig.ParseTimezones(lines).SequenceEqual(Config.AllowedTimezones, StringComparer.OrdinalIgnoreCase);

    public async Task ApplyTimeZoneAsync(string id)
    {
        if (!Require())
            return;
        ChangingZone = true;
        SetNotice("SettingTimeZone");
        try
        {
            var response = await CallAsync(client => client.SetTimeZoneAsync(id));
            if (response is null)
                return;
            if (response is { Ok: true, Result: true })
                SetNotice("TimeZoneSet", StatusTone.Green);
            else
                SetNotice(response.Error == DaemonProtocol.NotAuthorized ? "NotAuthorized" : "TimeZoneNotSet", StatusTone.Red);
        }
        finally
        {
            ChangingZone = false;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Exit from the tray: asks the service to lift protection and go idle. Returns false only when the service
    /// reported layers it could not remove. A user who may not stop protection just closes the tray.
    /// </summary>
    public async Task<bool> ExitAsync()
    {
        var clean = true;
        if (CanModify && await CallAsync(client => client.ShutdownAsync()) is { Ok: true } response)
            clean = response.Result;
        await DisposeAsync();
        return clean;
    }

    private async Task ChangeAsync(Action<AppConfig> edit)
    {
        if (!Require())
            return;
        var next = Config.Snapshot();
        edit(next);
        var response = await CallAsync(client => client.SaveSettingsAsync(next));
        if (response is null)
            return;
        if (response is { Ok: true, Result: true })
        {
            if (NoticeKey is "SettingsNotSaved" or "NotAuthorized" or "UnknownZoneIds")
                SetNotice(null);
        }
        else
        {
            SetNotice(response.Error == DaemonProtocol.NotAuthorized ? "NotAuthorized" : "SettingsNotSaved", StatusTone.Red);
        }
    }

    private async Task SendAsync(Func<IDaemonClient, Task<DaemonResponse>> call)
    {
        if (!Require())
            return;
        var response = await CallAsync(call);
        if (response is { Ok: false, Error: DaemonProtocol.NotAuthorized })
            SetNotice("NotAuthorized", StatusTone.Red);
    }

    /// <summary>Sends a request and applies the state it returns; null when the service could not be reached.</summary>
    private async Task<DaemonResponse?> CallAsync(Func<IDaemonClient, Task<DaemonResponse>> call)
    {
        if (_client is not { } client)
        {
            SetNotice("ServiceUnavailable", StatusTone.Amber);
            return null;
        }
        try
        {
            var response = await call(client);
            Apply(response.State);
            return response;
        }
        catch (IOException)
        {
            SetNotice("ServiceUnavailable", StatusTone.Amber);
            return null;
        }
    }

    private bool Require()
    {
        if (CanModify)
            return true;
        SetNotice(Connected ? "NotAuthorized" : "ServiceUnavailable", Connected ? StatusTone.Red : StatusTone.Amber);
        return false;
    }

    private void Apply(DaemonState? state)
    {
        if (state is null || _stop.IsCancellationRequested)
            return;
        State = state;
        Changed?.Invoke();
    }

    private void SetNotice(string? key, StatusTone tone = StatusTone.Muted)
    {
        NoticeKey = key;
        NoticeTone = tone;
        Changed?.Invoke();
    }

    private static (string, StatusTone) Describe(CheckState? state) => state switch
    {
        CheckState.Ok => ("Allowed", StatusTone.Green),
        CheckState.Violation => ("OutsideRules", StatusTone.Red),
        CheckState.Unknown => ("Unavailable", StatusTone.Amber),
        _ => ("NotChecked", StatusTone.Muted)
    };

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested)
            return;
        _stop.Cancel();
        try { await _run; }
        catch (OperationCanceledException) { }
        _stop.Dispose();
    }
}
