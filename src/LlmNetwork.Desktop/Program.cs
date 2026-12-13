using Avalonia;

namespace LlmNetwork;

internal sealed record DesktopOptions(bool Background, string? Socket)
{
    public const string Usage = """
        Usage: llm-network [--background] [--socket PATH]

          --background   Start in the tray without opening the panel (used at sign-in).
          --socket PATH  The protection service's control socket (default: the service's standard location).
        """;

    public static DesktopOptions? Parse(IReadOnlyList<string> args)
    {
        var options = new DesktopOptions(false, null);
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--background": options = options with { Background = true }; break;
                case "--socket" when i + 1 < args.Count: options = options with { Socket = args[++i] }; break;
                default: return null;
            }
        }
        return options;
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (DesktopOptions.Parse(args) is not { } options)
        {
            Console.Error.WriteLine(DesktopOptions.Usage);
            return 64;
        }
        using var instance = SingleInstance.TryAcquire(SingleInstance.DefaultPath, show: !options.Background);
        if (instance is null)
            return 0; // Already running; it was asked to show the panel.

        App.Options = options;
        App.Instance = instance;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime([], Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
