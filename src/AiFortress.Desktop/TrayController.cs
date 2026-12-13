using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace AiFortress;

/// <summary>
/// The tray icon and its menu (Open, Check now, Protection, Exit), as on Windows. Exit asks the service to lift
/// protection before the tray closes.
/// </summary>
internal sealed class TrayController
{
    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly PanelModel _model;
    private readonly TrayIcon _tray;
    private readonly NativeMenuItem _open = new();
    private readonly NativeMenuItem _checkNow = new();
    private readonly NativeMenuItem _protection = new() { ToggleType = MenuItemToggleType.CheckBox };
    private readonly NativeMenuItem _exit = new();
    private PanelWindow? _window;
    private StatusTone? _iconTone;
    private bool _exiting;

    public TrayController(Application application, IClassicDesktopStyleApplicationLifetime lifetime, DesktopOptions options,
        SingleInstance? instance)
    {
        _lifetime = lifetime;
        var macOS = OperatingSystem.IsMacOS();
        var zones = new UnixTimeZoneService(new DryRunCommandRunner(), UnixRoot.System, _ => false, macOS: macOS);
        _model = new PanelModel(
            async token => await DaemonClient.ConnectAsync(options.Socket, token),
            zones.IsKnown,
            action => Dispatcher.UIThread.Post(action));

        _open.Click += (_, _) => ShowPanel();
        _checkNow.Click += async (_, _) =>
        {
            ShowPanel();
            await _model.CheckNowAsync();
        };
        _protection.Click += async (_, _) =>
        {
            await _model.ToggleProtectionAsync();
            if (_model.NoticeKey is "SettingsNotSaved" or "NotAuthorized")
                ShowPanel();
        };
        _exit.Click += async (_, _) => await ExitAsync();

        _tray = new TrayIcon
        {
            Menu = new NativeMenu { Items = { _open, _checkNow, new NativeMenuItemSeparator(), _protection,
                new NativeMenuItemSeparator(), _exit } },
            IsVisible = true
        };
        // Not every Linux tray host reports clicks; "Open" in the menu always works.
        _tray.Clicked += (_, _) =>
        {
            if (_window?.IsVisible == true)
                _window.Hide();
            else
                ShowPanel();
        };
        TrayIcon.SetIcons(application, [_tray]);

        _model.Changed += Refresh;
        if (instance is not null)
            instance.ShowRequested += () => Dispatcher.UIThread.Post(() => ShowPanel());
        Refresh();
        _model.Start(resume: true);
        if (!options.Background)
            ShowPanel();
    }

    public PanelWindow ShowPanel()
    {
        if (_exiting)
            return _window!;
        _window ??= new PanelWindow(_model, OperatingSystem.IsMacOS());
        _window.Refresh();
        if (!_window.IsVisible)
        {
            // Top-right of the primary screen: Wayland cannot place a window next to the tray icon.
            var screen = _window.Screens.Primary;
            if (screen is not null)
            {
                var area = screen.WorkingArea;
                var scale = screen.Scaling;
                _window.Position = new PixelPoint(area.Right - (int)((_window.Width + 12) * scale), area.Y + (int)(12 * scale));
            }
            _window.Show();
        }
        _window.Activate();
        return _window;
    }

    private void Refresh()
    {
        var language = _model.Language;
        var status = _model.Status;
        if (_iconTone != status.Tone)
        {
            _tray.Icon = FortressIcon.Create(FortressIcon.ColorOf(status.Tone));
            _iconTone = status.Tone;
        }
        _tray.ToolTipText = _model.Tooltip;
        _open.Header = language["Open"];
        _checkNow.Header = language["CheckNow"];
        _checkNow.IsEnabled = _model.CanModify && !_model.Checking && !_exiting;
        _protection.Header = language["Protection"];
        _protection.IsChecked = _model.Running && _model.Config.ProtectionEnabled;
        _protection.IsEnabled = _model.CanModify && !_exiting;
        _exit.Header = language["Exit"];
        _window?.Refresh();
    }

    private async Task ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        var language = _model.Language;
        var clean = await _model.ExitAsync();
        if (!clean)
            await ShowCleanupErrorAsync(language);
        _tray.IsVisible = false;
        if (_window is not null)
        {
            _window.Exiting = true;
            _window.Close();
        }
        _lifetime.Shutdown();
    }

    private static async Task ShowCleanupErrorAsync(Localization language)
    {
        var ok = new Button { Content = "OK", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = Product.Name, Width = 380, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 12,
                Children = { new TextBlock { Text = language["CleanupError"], TextWrapping = Avalonia.Media.TextWrapping.Wrap }, ok }
            }
        };
        ok.Click += (_, _) => dialog.Close();
        var closed = new TaskCompletionSource();
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.Show();
        await closed.Task;
    }
}
