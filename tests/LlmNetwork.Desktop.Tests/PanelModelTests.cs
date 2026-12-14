namespace LlmNetwork.Desktop.Tests;

public sealed class PanelModelTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly FakeService _service = new();

    private PanelModel Create(Func<CancellationToken, Task<IDaemonClient>>? connect = null) =>
        new(connect ?? (_ => Task.FromResult<IDaemonClient>(_service)), zone => zone is "Pacific Standard Time" or "America/Toronto",
            action => action(), TimeSpan.FromMilliseconds(10));

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException();
            await Task.Delay(5);
        }
    }

    private async Task<PanelModel> Connected(bool resume = false)
    {
        var model = Create();
        model.Start(resume);
        await Until(() => model.Connected);
        return model;
    }

    [Fact]
    public async Task WithoutTheServiceTheStatusSaysSoAndCommandsAreNotSent()
    {
        await using var model = Create(_ => throw new IOException("no socket"));
        model.Start(resume: true);
        Assert.Equal(new StatusPresentation("ServiceUnavailable", StatusTone.Amber), model.Status);
        Assert.False(model.CanModify);
        await model.CheckNowAsync();
        Assert.Equal("ServiceUnavailable", model.NoticeKey);
        Assert.Empty(_service.Requests);
    }

    [Fact]
    public async Task KeepsRetryingUntilTheServiceAnswers()
    {
        var attempts = 0;
        await using var model = Create(_ => ++attempts < 3 ? throw new IOException() : Task.FromResult<IDaemonClient>(_service));
        model.Start(resume: false);
        await Until(() => model.Connected);
        Assert.Equal(3, attempts);
        Assert.Equal(["subscribe"], _service.Requests);
    }

    [Fact]
    public async Task OpeningTheTrayResumesAStoppedService()
    {
        _service.State = FakeService.Create(running: false);
        await using var model = await Connected(resume: true);
        await Until(() => model.Running);
        Assert.Equal(["subscribe", "resume"], _service.Requests);
    }

    [Fact]
    public async Task AUserWhoMayNotModifyCannotResumeAndSeesWhy()
    {
        _service.State = FakeService.Create(running: false, canModify: false);
        await using var model = await Connected(resume: true);
        Assert.Equal(["subscribe"], _service.Requests);
        Assert.Equal(new StatusPresentation("ServiceStopped", StatusTone.Muted), model.Status);

        _service.State = FakeService.Create(canModify: false);
        _service.Push(_service.State);
        await model.ToggleProtectionAsync();
        Assert.Equal("NotAuthorized", model.NoticeKey);
        Assert.DoesNotContain(_service.Requests, request => request.StartsWith("save"));
    }

    [Fact]
    public async Task PushedStatesAreShownAndADroppedConnectionReconnects()
    {
        var connections = 0;
        await using var model = Create(_ =>
        {
            connections++;
            return Task.FromResult<IDaemonClient>(_service);
        });
        var changes = 0;
        model.Changed += () => changes++;
        model.Start(resume: false);
        await Until(() => model.Connected);

        _service.Push(FakeService.Create(last: new CheckResult(CheckState.Ok, CheckState.Ok, "192.0.2.14", "US", "America/New_York")));
        Assert.Equal("Matching", model.Status.Key);
        Assert.Equal("192.0.2.14  ·  US", model.IpText);
        Assert.Equal(("Allowed", StatusTone.Green), model.ZoneState);
        Assert.True(changes >= 2);

        _service.Drop();
        await Until(() => connections == 2 && model.Connected);
        Assert.True(_service.Disposed);
    }

    [Fact]
    public async Task ChoosingACountryLoadsItsDefaultZones()
    {
        await using var model = await Connected();
        await model.SetCountryAsync("CA");
        Assert.Equal($"save CA {string.Join("|", AppConfig.DefaultTimeZones("CA"))}", _service.Requests[^1]);
        Assert.Equal("CA", model.Config.CountryCode);
    }

    [Fact]
    public async Task OnlyKnownZonesCanBeSaved()
    {
        await using var model = await Connected();
        await model.SaveZonesAsync(["Pacific Standard Time", "Nowhere/City"]);
        Assert.Equal("UnknownZoneIds", model.NoticeKey);
        Assert.Equal(StatusTone.Red, model.NoticeTone);
        Assert.DoesNotContain(_service.Requests, request => request.StartsWith("save"));

        await model.SaveZonesAsync([" Pacific Standard Time ", "", "America/Toronto", "pacific standard time"]);
        Assert.Equal("save US Pacific Standard Time|America/Toronto", _service.Requests[^1]);
        Assert.Null(model.NoticeKey);
        Assert.False(model.HasZoneEdits(["Pacific Standard Time", "America/Toronto"]));
        Assert.True(model.HasZoneEdits(["Pacific Standard Time"]));
    }

    [Fact]
    public async Task AFailedSaveIsReportedAndTheNextSuccessClearsIt()
    {
        await using var model = await Connected();
        _service.SaveResult = false;
        await model.SetIntervalAsync(90);
        Assert.Equal("SettingsNotSaved", model.NoticeKey);
        Assert.Equal(30, model.Config.CheckIntervalSeconds);

        _service.SaveResult = true;
        await model.SetIntervalAsync(99999);
        Assert.Null(model.NoticeKey);
        Assert.Equal(AppConfig.MaximumInterval, model.Config.CheckIntervalSeconds);
    }

    [Theory]
    [InlineData(true, "TimeZoneSet", "Green")]
    [InlineData(false, "TimeZoneNotSet", "Red")]
    public async Task SettingTheTimeZoneReportsTheOutcome(bool succeeds, string notice, string toneName)
    {
        var tone = Enum.Parse<StatusTone>(toneName);
        await using var model = await Connected();
        _service.TimeZoneResult = succeeds;
        await model.ApplyTimeZoneAsync("America/Chicago");
        Assert.Equal("set-time-zone America/Chicago", _service.Requests[^1]);
        Assert.Equal((notice, tone), (model.NoticeKey, model.NoticeTone));
        Assert.False(model.ChangingZone);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task ExitLiftsProtectionWhenAllowed(bool canModify, bool clean, bool expected)
    {
        _service.State = FakeService.Create(canModify: canModify);
        _service.CleanShutdown = clean;
        var model = await Connected();
        Assert.Equal(expected, await model.ExitAsync());
        Assert.Equal(canModify, _service.Requests.Contains("shutdown"));
    }

    [Fact]
    public async Task TextsFollowTheChosenLanguage()
    {
        _service.State = FakeService.Create(config: new AppConfig { Language = "fa", ProtectionEnabled = false });
        await using var model = await Connected();
        var persian = Localization.ForLanguage("fa");
        Assert.True(model.Language.RightToLeft);
        Assert.Equal(persian["Disabled"], model.ProtectionText);
        Assert.Equal(persian["Started"], model.ActivityLines.Single()[12..]);
        Assert.True(model.Tooltip.Length <= 63);
    }
}
