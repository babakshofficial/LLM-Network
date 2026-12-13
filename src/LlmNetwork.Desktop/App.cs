using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace LlmNetwork;

internal sealed class App : Application
{
    public static DesktopOptions Options { get; set; } = new(false, null);
    public static SingleInstance? Instance { get; set; }

    internal TrayController? Tray { get; private set; }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Tray = new TrayController(this, desktop, Options, Instance);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
