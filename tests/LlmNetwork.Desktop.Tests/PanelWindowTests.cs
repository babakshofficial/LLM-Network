using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace LlmNetwork.Desktop.Tests;

public static class HeadlessApp
{
    /// <summary>Set to a directory to save screenshots of the panel there, rendered with Skia instead of the test drawing stub.</summary>
    public const string PreviewVariable = "LLM_NETWORK_PREVIEW_DIRECTORY";

    public static string? PreviewDirectory => Environment.GetEnvironmentVariable(PreviewVariable) is { Length: > 0 } directory ? directory : null;

    public static AppBuilder BuildAvaloniaApp() => PreviewDirectory is null
        ? AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions())
        : AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>The real panel window, rendered headless, driven against the in-memory service.</summary>
public sealed class PanelWindowTests
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetLogicalDescendants().OfType<T>().Single(control => control.Name == name);

    private static (PanelWindow Window, PanelModel Model) Open(FakeService service)
    {
        var model = new PanelModel(_ => Task.FromResult<IDaemonClient>(service), _ => true, action => action());
        var window = new PanelWindow(model, macOS: false);
        model.Changed += window.Refresh;
        model.Start(resume: false);
        window.Show();
        return (window, model);
    }

    [Fact]
    public Task ShowsTheServiceStateOnThreeTabs() => Session.Dispatch(() =>
    {
        var service = new FakeService();
        var (window, model) = Open(service);
        Assert.True(model.Connected);

        Assert.True(Find<Button>(window, "CheckNow").IsVisible);
        Assert.Equal("Check now", Find<Button>(window, "CheckNow").Content);
        Find<Button>(window, "LocationTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, window.Page);
        var countries = Find<ComboBox>(window, "Country");
        Assert.Equal("United States", countries.SelectedItem);
        Assert.Equal(string.Join("\n", AppConfig.Countries["US"]), Find<TextBox>(window, "AllowedTimeZones").Text);
        Assert.Equal(["America/New_York", "America/Chicago"], Find<ComboBox>(window, "TimeZone").ItemsSource!.Cast<string>());
        window.Close();
        return Task.CompletedTask;
    }, CancellationToken.None);

    [Fact]
    public Task TogglesSaveSettingsThroughTheService() => Session.Dispatch(async () =>
    {
        var service = new FakeService();
        var (window, model) = Open(service);
        Find<ToggleSwitch>(window, "FailClosed").IsChecked = true;
        await Task.Yield();
        Assert.True(model.Config.FailClosed);
        Assert.StartsWith("save US", service.Requests[^1]);
        Assert.Null(window.GetLogicalDescendants().OfType<ToggleSwitch>().FirstOrDefault(toggle => toggle.Name == "MacBrowserPolicy"));
        window.Close();
    }, CancellationToken.None);

    [Fact]
    public Task PersianMirrorsTheLayoutAndTranslates() => Session.Dispatch(() =>
    {
        var service = new FakeService { State = FakeService.Create(config: new AppConfig { Language = "fa" }) };
        var (window, _) = Open(service);
        Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
        Assert.Equal(Localization.ForLanguage("fa")["CheckNow"], Find<Button>(window, "CheckNow").Content);
        Assert.Equal(FlowDirection.LeftToRight, Find<TextBox>(window, "AllowedTimeZones").FlowDirection);
        window.Close();
        return Task.CompletedTask;
    }, CancellationToken.None);

    [Fact]
    public Task NonAdministratorsSeeAReadOnlyPanel() => Session.Dispatch(() =>
    {
        var service = new FakeService { State = FakeService.Create(canModify: false) };
        var (window, _) = Open(service);
        Assert.False(Find<ToggleSwitch>(window, "Protection").IsEnabled);
        Assert.False(Find<Button>(window, "CheckNow").IsEnabled);
        Assert.False(Find<ComboBox>(window, "Country").IsEnabled);
        Assert.Contains(window.GetLogicalDescendants().OfType<TextBlock>(),
            block => block.Text == Localization.ForLanguage("en")["ReadOnly"]);
        window.Close();
        return Task.CompletedTask;
    }, CancellationToken.None);

    [Fact]
    public Task MacOSAddsTheExperimentalBrowserToggle() => Session.Dispatch(() =>
    {
        var model = new PanelModel(_ => Task.FromResult<IDaemonClient>(new FakeService()), _ => true, action => action());
        var window = new PanelWindow(model, macOS: true);
        Assert.Single(window.GetLogicalDescendants().OfType<ToggleSwitch>(), toggle => toggle.Name == "MacBrowserPolicy");
        return Task.CompletedTask;
    }, CancellationToken.None);

    [Fact]
    public Task ClickingAnActivityEntryShowsAllOfIt() => Session.Dispatch(() =>
    {
        const string failure = "api.country.is: no connection · ipinfo.io: HTTP 429 · get.geojs.io: timed out";
        var service = new FakeService();
        service.State = service.State with
        {
            Activity = [.. service.State.Activity, new ActivityRecord(new DateTimeOffset(2026, 1, 2, 3, 5, 0, TimeSpan.Zero),
                "NetworkUnknown", [failure])],
        };
        var (window, _) = Open(service);
        var detail = Find<SelectableTextBlock>(window, "ActivityDetail");
        Assert.False(detail.IsVisible);

        var activity = Find<ListBox>(window, "Activity");
        activity.SelectedIndex = 1;
        Assert.True(detail.IsVisible);
        Assert.EndsWith(failure, detail.Text);

        // A new entry arrives: the clicked one stays selected and shown.
        service.Push(service.State with
        {
            Activity = [.. service.State.Activity, new ActivityRecord(new DateTimeOffset(2026, 1, 2, 3, 6, 0, TimeSpan.Zero), "Started", [])],
        });
        Assert.Equal(1, activity.SelectedIndex);
        Assert.EndsWith(failure, detail.Text);
        window.Close();
        return Task.CompletedTask;
    }, CancellationToken.None);

    [Fact]
    public Task SavesPreviewsWhenAsked() => Session.Dispatch(() =>
    {
        if (HeadlessApp.PreviewDirectory is not { } directory)
            return Task.CompletedTask;
        Directory.CreateDirectory(directory);
        foreach (var language in new[] { "en", "fa" })
        {
            // Sample data only: a documentation IP address and the default US rules.
            var config = new AppConfig { Language = language };
            config.Normalize();
            var last = new CheckResult(CheckState.Ok, CheckState.Ok, "203.0.113.24", "US", "America/New_York");
            var activity = new[]
            {
                new ActivityRecord(new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero), "Started", []),
                new ActivityRecord(new DateTimeOffset(2026, 12, 14, 9, 30, 1, TimeSpan.Zero), "CheckCompleted", ["US", "America/New_York"]),
            };
            var zones = AppConfig.Countries["US"].Select(id => TimeZoneIds.ToIana(id, "US") ?? id).Distinct()
                .Select(id => new TimeZoneOption(id, id)).ToArray();
            var service = new FakeService
            {
                State = new DaemonState(true, false, true, "Matching", StatusTone.Green, config, last, activity, zones, ["Claude"]),
            };
            var (window, _) = Open(service);
            Save(window, Path.Combine(directory, $"{language}-overview.png"));
            Find<Button>(window, "LocationTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Save(window, Path.Combine(directory, $"{language}-location.png"));
            window.Close();
        }
        return Task.CompletedTask;
    }, CancellationToken.None);

    private static void Save(Window window, string path)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    [Fact]
    public Task TheTrayIconRendersInEveryTone() => Session.Dispatch(() =>
    {
        foreach (var tone in Enum.GetValues<StatusTone>())
            Assert.NotNull(AppIcon.Create(AppIcon.ColorOf(tone)));
        return Task.CompletedTask;
    }, CancellationToken.None);
}
