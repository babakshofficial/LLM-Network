using System.Drawing;

namespace AiFortress;

internal sealed class TrayApp : ApplicationContext
{
    private readonly ProtectionEngine _engine;
    private readonly string[] _serviceNames;
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 150 };

    private MainForm? _form;
    private Icon? _icon;
    private Color _iconColor;
    private ToolStripMenuItem? _checkItem;

    private AppConfig Config => _engine.Config;
    private Localization Language => Localization.ForLanguage(Config.Language);

    internal TrayApp(ConfigStore store, Checker checker,
        Func<AppConfig, bool, Action<string, object[]>, Task<bool>> enforce,
        IReadOnlyList<ServiceProfile> profiles)
    {
        _engine = new ProtectionEngine(store, checker, enforce, WindowsTimeZone.SetAsync);
        _serviceNames = profiles.Select(profile => profile.Name).ToArray();
        _tray = new NotifyIcon { Text = "AiFortress", ContextMenuStrip = _menu };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || _engine.IsExiting)
                return;
            if (_form?.Visible == true)
                _form.Hide();
            else
                Open(Screen.FromPoint(Cursor.Position));
        };
        RebuildMenu();
        SetIcon(Theme.Muted);
        _tray.Visible = true;

        _timer.Tick += (_, _) =>
        {
            UpdateInterval();
            _ = CheckNowAsync();
        };
        _timer.Start();
        _engine.ActivityChanged += () => _form?.RefreshActivity(_engine.Activity);
        _engine.StatusChanged += RefreshPresentation;
        _engine.SettingsChanged += OnSettingsChanged;
    }

    private void RebuildMenu()
    {
        var previousItems = _menu.Items.Cast<ToolStripItem>().ToArray();
        _menu.Items.Clear();
        foreach (var item in previousItems)
            item.Dispose();

        var language = Language;
        _menu.RightToLeft = language.RightToLeft ? RightToLeft.Yes : RightToLeft.No;
        _menu.Items.Add(language["Open"], null, (_, _) => Open());
        _checkItem = new ToolStripMenuItem(language["CheckNow"], null, (_, _) =>
        {
            Open();
            _ = CheckNowAsync();
        }) { Enabled = !_engine.IsChecking };
        _menu.Items.Add(_checkItem);
        _menu.Items.Add(new ToolStripSeparator());
        var toggle = new ToolStripMenuItem(language["Protection"])
        {
            Checked = Config.ProtectionEnabled
        };
        toggle.Click += (_, _) =>
        {
            var next = Config.Snapshot();
            next.ProtectionEnabled = !next.ProtectionEnabled;
            if (!_engine.SaveSettings(next))
                Open();
        };
        _menu.Items.Add(toggle);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(language["Exit"], null, async (_, _) => await ExitAsync());
    }

    internal void ShowFromLauncher()
    {
        if (!_engine.IsExiting)
            Open(Screen.PrimaryScreen);
    }

    internal MainForm Open(Screen? screen = null)
    {
        _form ??= new MainForm(Config, CheckNowAsync, _engine.SaveSettings, _engine.ApplyTimeZoneAsync, _serviceNames);
        RefreshPresentation();
        _form.RefreshActivity(_engine.Activity);
        _form.ShowFlyout(screen ?? Screen.FromPoint(Cursor.Position));
        return _form;
    }

    private void OnSettingsChanged(AppConfig previous, AppConfig next)
    {
        UpdateInterval();
        _form?.UpdateSettings(next);
        if (next.Language != previous.Language || next.ProtectionEnabled != previous.ProtectionEnabled)
            RebuildMenu();
        RefreshPresentation();
    }

    private void UpdateInterval() => _timer.Interval = Config.CheckIntervalSeconds * 1000;

    internal Task CheckNowAsync() => _engine.CheckNowAsync();

    private void RefreshPresentation()
    {
        var checking = _engine.IsChecking;
        if (_checkItem is not null)
            _checkItem.Enabled = !checking && !_engine.IsExiting;

        var status = _engine.Status;
        var color = status.Tone switch
        {
            StatusTone.Green => Theme.Green,
            StatusTone.Amber => Theme.Amber,
            StatusTone.Red => Theme.Red,
            _ => Theme.Muted
        };
        SetIcon(color);
        var tip = $"AiFortress · {Language[status.Key]}";
        _tray.Text = tip[..Math.Min(tip.Length, 63)];
        _form?.RefreshStatus(_engine.Last, status.Key, color, checking);
    }

    private void SetIcon(Color color)
    {
        if (_iconColor == color)
            return;
        var previous = _icon;
        _icon = FortressIcon.Create(color);
        _tray.Icon = _icon;
        _iconColor = color;
        previous?.Dispose();
    }

    private async Task ExitAsync()
    {
        if (_engine.IsExiting)
            return;
        _timer.Stop();
        try
        {
            if (!await _engine.ShutdownAsync())
                MessageBox.Show(Language["CleanupError"], "AiFortress", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            ExitThread();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _engine.Dispose();
            _tray.Dispose();
            _icon?.Dispose();
            _menu.Dispose();
            _form?.Dispose();
        }
        base.Dispose(disposing);
    }
}
