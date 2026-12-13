using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace AiFortress.Desktop.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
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
    public Task TheTrayIconRendersInEveryTone() => Session.Dispatch(() =>
    {
        foreach (var tone in Enum.GetValues<StatusTone>())
            Assert.NotNull(FortressIcon.Create(FortressIcon.ColorOf(tone)));
        return Task.CompletedTask;
    }, CancellationToken.None);
}
