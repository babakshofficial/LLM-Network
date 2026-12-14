using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ShapePath = Avalonia.Controls.Shapes.Path;
using Avalonia.Layout;
using Avalonia.Media;

namespace LlmNetwork;

/// <summary>
/// The panel: Overview, Location and Settings, laid out like the Windows flyout. Every value comes from
/// <see cref="PanelModel"/>; this class only builds controls, copies values in and forwards edits.
/// </summary>
internal sealed class PanelWindow : Window
{
    private readonly PanelModel _model;
    private readonly bool _macOS;
    private readonly List<(Control Control, Action<Localization> Apply)> _texts = [];
    private readonly List<(ToggleSwitch Toggle, Func<AppConfig, bool> Read)> _toggles = [];
    private readonly Button[] _tabs;
    private readonly Control[] _pages;

    private readonly Button _protection = new() { Name = "ProtectionToggle", Width = 132, Height = 132,
        HorizontalAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(66) };
    private readonly ShapePath _protectionMark = new() { Data = AppIcon.Shape(), Stretch = Stretch.Uniform, Width = 44, Height = 44 };
    private readonly TextBlock _protectionState = Text(18, FontWeight.Bold, center: true);
    private readonly TextBlock _summary = Text(13, center: true);
    private readonly TextBlock _ip = Text(14, FontWeight.Bold);
    private readonly TextBlock _ipState = Text(12, FontWeight.Bold);
    private readonly TextBlock _zone = Text(14, FontWeight.Bold);
    private readonly TextBlock _zoneState = Text(12, FontWeight.Bold);
    private readonly TextBlock _services = Text(14, FontWeight.Bold);
    private readonly TextBlock _notice = Text(12) ;
    private readonly Button _check = new() { Name = "CheckNow", HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" } };

    private readonly ComboBox _countries = new() { Name = "Country", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _allowed = new() { Name = "AllowedTimeZones", AcceptsReturn = true, Height = 150,
        TextWrapping = TextWrapping.NoWrap, FlowDirection = FlowDirection.LeftToRight };
    private readonly Button _saveZones = new() { Name = "SaveTimeZones" };
    private readonly ComboBox _zones = new() { Name = "TimeZone", HorizontalAlignment = HorizontalAlignment.Stretch,
        FlowDirection = FlowDirection.LeftToRight };
    private readonly Button _apply = new() { Name = "SetTimeZone", HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center };

    private readonly ComboBox _languages = new() { Name = "Language", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly NumericUpDown _interval = new() { Name = "CheckInterval", Minimum = AppConfig.MinimumInterval,
        Maximum = AppConfig.MaximumInterval, Increment = 1, FormatString = "0", FlowDirection = FlowDirection.LeftToRight };
    private readonly ListBox _activity = new() { Name = "Activity", Height = 180 };
    // The whole of the entry last clicked: list rows are one line and cut long messages off.
    private readonly SelectableTextBlock _activityDetail = new() { Name = "ActivityDetail", TextWrapping = TextWrapping.Wrap,
        IsVisible = false, Margin = new Thickness(0, 8, 0, 0), FontSize = 12,
        Foreground = new SolidColorBrush(Color.FromRgb(242, 246, 255)) };

    private string[] _countryIds = [];
    private string[] _languageIds = [];
    private string[] _zoneIds = [];
    private bool _populating;
    private int _page;
    private List<string>? _shownZones;

    public PanelWindow(PanelModel model, bool macOS)
    {
        _model = model;
        _macOS = macOS;
        Title = Product.Name;
        Width = 420;
        Height = 660;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Background = new SolidColorBrush(Color.FromRgb(12, 17, 29));

        _tabs = new[] { "Overview", "LocationTab", "Settings" }.Select((key, index) =>
        {
            var tab = new Button { Name = key, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center };
            Localize(tab, language => tab.Content = language[key]);
            tab.Click += (_, _) => ShowPage(index);
            return tab;
        }).ToArray();
        _pages = [Scroll(BuildOverview()), Scroll(BuildLocation()), Scroll(BuildSettings())];

        var navigation = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var tab in _tabs)
            navigation.Children.Add(tab);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 10),
            Children =
            {
                new ShapePath { Data = AppIcon.Shape(), Fill = new SolidColorBrush(AppIcon.Accent), Width = 26, Height = 26,
                    Stretch = Stretch.Uniform },
                Text(20, FontWeight.Bold, Product.Name)
            } };
        var body = new Panel();
        foreach (var page in _pages)
            body.Children.Add(page);
        var frame = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(navigation, Dock.Bottom);
        DockPanel.SetDock(_notice, Dock.Bottom);
        frame.Children.Add(header);
        frame.Children.Add(navigation);
        frame.Children.Add(_notice);
        frame.Children.Add(body);
        Content = frame;

        BindEvents();
        ShowPage(0);
        Refresh();
    }

    /// <summary>Copies the model into the controls. Called whenever the model changes.</summary>
    public void Refresh()
    {
        _populating = true;
        try
        {
            var language = _model.Language;
            var config = _model.Config;
            FlowDirection = language.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            foreach (var (_, apply) in _texts)
                apply(language);

            var status = _model.Status;
            var stateColor = !config.ProtectionEnabled || !_model.Running ? AppIcon.ColorOf(StatusTone.Muted)
                : _model.Checking || status.Key == "Waiting" ? AppIcon.Accent : AppIcon.ColorOf(status.Tone);
            _protectionMark.Fill = new SolidColorBrush(stateColor);
            _protection.BorderBrush = new SolidColorBrush(stateColor);
            _protection.BorderThickness = new Thickness(2);
            ToolTip.SetTip(_protection, language[config.ProtectionEnabled ? "PauseProtection" : "ResumeProtection"]);
            _protectionState.Text = _model.ProtectionText;
            _summary.Text = _model.SummaryText;
            _ip.Text = _model.IpText;
            _zone.Text = _model.ZoneText;
            SetState(_ipState, _model.IpState, language);
            SetState(_zoneState, _model.ZoneState, language);
            _services.Text = string.Join("  ·  ", _model.Services);
            _check.Content = language[_model.Checking ? "CheckingButton" : "CheckNow"];

            _countryIds = AppConfig.CountryCodesByName(language);
            _countries.ItemsSource = _countryIds.Select(code => language["Country" + code]).ToArray();
            _countries.SelectedIndex = Array.IndexOf(_countryIds, config.CountryCode);
            _languageIds = Localization.Available.Select(catalog => catalog.Code).ToArray();
            _languages.ItemsSource = Localization.Available.Select(catalog => catalog.Name).ToArray();
            _languages.SelectedIndex = Array.IndexOf(_languageIds, language.Code);
            _interval.Value = config.CheckIntervalSeconds;
            foreach (var (toggle, read) in _toggles)
                toggle.IsChecked = read(config);

            // Like the Windows panel, keep an unsaved draft until the saved list itself changes.
            if (_shownZones is null || !_shownZones.SequenceEqual(config.AllowedTimezones, StringComparer.Ordinal))
            {
                _shownZones = [.. config.AllowedTimezones];
                _allowed.Text = string.Join("\n", config.AllowedTimezones);
            }
            var selectedZone = _zones.SelectedIndex >= 0 && _zones.SelectedIndex < _zoneIds.Length ? _zoneIds[_zones.SelectedIndex] : null;
            _zoneIds = _model.TimeZones.Select(zone => zone.Id).ToArray();
            _zones.ItemsSource = _model.TimeZones.Select(zone => zone.Label).ToArray();
            _zones.SelectedIndex = Math.Max(0, selectedZone is null ? 0 : Array.IndexOf(_zoneIds, selectedZone));

            var lines = _model.ActivityLines;
            _activity.ItemsSource = lines;
            // Keep the clicked entry selected while new ones arrive; otherwise follow the newest.
            var selected = _activityDetail.IsVisible ? lines.ToList().LastIndexOf(_activityDetail.Text ?? "") : -1;
            if (selected >= 0)
                _activity.SelectedIndex = selected;
            else if (lines.Count > 0)
                _activity.ScrollIntoView(lines.Count - 1);

            var editable = _model.CanModify;
            foreach (var control in new Control[] { _protection, _countries, _allowed, _languages, _interval })
                control.IsEnabled = editable;
            foreach (var (toggle, _) in _toggles)
                toggle.IsEnabled = editable;
            _check.IsEnabled = editable && !_model.Checking && !_model.ChangingZone;
            UpdateZoneButtons();

            // The status line already says when the service is unreachable; the notice covers the other cases.
            var noticeKey = _model.NoticeKey is "ServiceUnavailable" && !_model.Connected ? null
                : _model.NoticeKey ?? (!_model.Connected ? null
                : !_model.CanModify && _model.Running ? "ReadOnly" : !_model.Running ? "ServiceStopped" : null);
            _notice.Text = noticeKey is null ? "" : language[noticeKey];
            _notice.Foreground = new SolidColorBrush(AppIcon.ColorOf(_model.NoticeKey is null ? StatusTone.Muted : _model.NoticeTone));
        }
        finally
        {
            _populating = false;
        }
    }

    private Control BuildOverview()
    {
        _protection.Content = _protectionMark;
        var services = new StackPanel { Spacing = 4 };
        services.Children.Add(Caption("MonitoredServices"));
        services.Children.Add(_services);
        var cards = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        var ipCard = Card(Caption("PublicIp"), _ip, _ipState);
        var zoneCard = Card(Caption("WindowsTimeZone"), _zone, _zoneState);
        Grid.SetColumn(zoneCard, 2);
        cards.Children.Add(ipCard);
        cards.Children.Add(zoneCard);
        return new StackPanel
        {
            Spacing = 10,
            Children = { Card(_protection, _protectionState, _summary), cards, Card(services), _check }
        };
    }

    private Control BuildLocation()
    {
        var saveRow = new DockPanel();
        DockPanel.SetDock(_saveZones, Dock.Right);
        saveRow.Children.Add(_saveZones);
        saveRow.Children.Add(Caption("AllowedTimeZonesHint"));
        Localize(_saveZones, language => _saveZones.Content = language["SaveTimeZones"]);
        Localize(_apply, language =>
        {
            _apply.Content = language["SetTimeZone"];
            ToolTip.SetTip(_apply, language["SetTimeZoneHint"]);
        });
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Heading("Location"),
                Card(Caption("RequiredCountry"), _countries),
                Card(Heading("AllowedTimeZones"), _allowed, saveRow),
                Card(Caption("WindowsTimeZone"), _zones, _apply)
            }
        };
    }

    private Control BuildSettings()
    {
        var preferences = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*") };
        var languageField = new StackPanel { Spacing = 4, Children = { Caption("Language"), _languages } };
        var intervalField = new StackPanel { Spacing = 4, Children = { Caption("Interval"), _interval } };
        Grid.SetColumn(intervalField, 2);
        preferences.Children.Add(languageField);
        preferences.Children.Add(intervalField);

        var rules = new StackPanel { Spacing = 2 };
        rules.Children.Add(Heading("Rules"));
        AddToggle(rules, "Protection", config => config.ProtectionEnabled, (config, value) => config.ProtectionEnabled = value);
        AddToggle(rules, "CloseProcesses", config => config.KillProcesses, (config, value) => config.KillProcesses = value);
        AddToggle(rules, "Firewall", config => config.BlockFirewall, (config, value) => config.BlockFirewall = value);
        AddToggle(rules, "Hosts", config => config.BlockHosts, (config, value) => config.BlockHosts = value);
        AddToggle(rules, "Browser", config => config.BlockBrowserPolicy, (config, value) => config.BlockBrowserPolicy = value);
        if (_macOS)
            AddToggle(rules, "MacBrowserPolicy", config => config.MacBrowserPolicy, (config, value) => config.MacBrowserPolicy = value);
        AddToggle(rules, "FailClosed", config => config.FailClosed, (config, value) => config.FailClosed = value);

        return new StackPanel
        {
            Spacing = 10,
            Children = { Heading("Settings"), Card(preferences), Card(rules), Card(Heading("Activity"), _activity, _activityDetail) }
        };
    }

    private void AddToggle(StackPanel parent, string key, Func<AppConfig, bool> read, Action<AppConfig, bool> write)
    {
        var toggle = new ToggleSwitch { Name = key, OnContent = null, OffContent = null };
        var label = Text(13);
        Localize(label, language => label.Text = language[key]);
        var row = new DockPanel();
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);
        row.Children.Add(label);
        label.VerticalAlignment = VerticalAlignment.Center;
        toggle.IsCheckedChanged += async (_, _) =>
        {
            if (_populating)
                return;
            var value = toggle.IsChecked == true;
            await _model.SetOptionAsync(config => write(config, value));
        };
        _toggles.Add((toggle, read));
        parent.Children.Add(row);
    }

    private void BindEvents()
    {
        _protection.Click += async (_, _) => await _model.ToggleProtectionAsync();
        _check.Click += async (_, _) => await _model.CheckNowAsync();
        _countries.SelectionChanged += async (_, _) =>
        {
            if (!_populating && _countries.SelectedIndex >= 0 && _countryIds[_countries.SelectedIndex] != _model.Config.CountryCode)
                await _model.SetCountryAsync(_countryIds[_countries.SelectedIndex]);
        };
        _languages.SelectionChanged += async (_, _) =>
        {
            if (!_populating && _languages.SelectedIndex >= 0 && _languageIds[_languages.SelectedIndex] != _model.Config.Language)
                await _model.SetLanguageAsync(_languageIds[_languages.SelectedIndex]);
        };
        _interval.ValueChanged += async (_, e) =>
        {
            if (!_populating && e.NewValue is { } value && (int)value != _model.Config.CheckIntervalSeconds)
                await _model.SetIntervalAsync((int)value);
        };
        _allowed.TextChanged += (_, _) => UpdateZoneButtons();
        _zones.SelectionChanged += (_, _) => UpdateZoneButtons();
        _activity.SelectionChanged += (_, _) =>
        {
            if (_activity.SelectedItem is not string line)
                return;
            _activityDetail.Text = line;
            _activityDetail.IsVisible = true;
        };
        _saveZones.Click += async (_, _) => await _model.SaveZonesAsync(Lines(_allowed.Text));
        _apply.Click += async (_, _) =>
        {
            if (_zones.SelectedIndex >= 0 && _zones.SelectedIndex < _zoneIds.Length)
                await _model.ApplyTimeZoneAsync(_zoneIds[_zones.SelectedIndex]);
        };
        Closing += (_, e) =>
        {
            // The close button hides the panel; the tray keeps running, as on Windows.
            if (!Exiting)
            {
                e.Cancel = true;
                Hide();
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
                Hide();
        };
    }

    /// <summary>Set before the app shuts down, so closing really closes.</summary>
    public bool Exiting { get; set; }

    private void UpdateZoneButtons()
    {
        if (_populating)
            return;
        var hasEdits = _model.HasZoneEdits(Lines(_allowed.Text));
        _saveZones.IsEnabled = _model.CanModify && hasEdits && !_model.ChangingZone;
        _apply.IsEnabled = _model.CanModify && !hasEdits && !_model.ChangingZone && _zones.SelectedIndex >= 0 && _zoneIds.Length > 0;
    }

    public void ShowPage(int index)
    {
        _page = index;
        for (var i = 0; i < _pages.Length; i++)
        {
            _pages[i].IsVisible = i == index;
            _tabs[i].FontWeight = i == index ? FontWeight.Bold : FontWeight.Normal;
        }
    }

    public int Page => _page;

    private static IEnumerable<string?> Lines(string? text) => (text ?? "").Split('\n');

    private static void SetState(TextBlock block, (string Key, StatusTone Tone) state, Localization language)
    {
        block.Text = language[state.Key];
        block.Foreground = new SolidColorBrush(AppIcon.ColorOf(state.Tone));
    }

    private TextBlock Caption(string key)
    {
        var block = Text(12);
        block.Foreground = new SolidColorBrush(AppIcon.ColorOf(StatusTone.Muted));
        Localize(block, language => block.Text = language[key]);
        return block;
    }

    private TextBlock Heading(string key)
    {
        var block = Text(15, FontWeight.Bold);
        Localize(block, language => block.Text = language[key]);
        return block;
    }

    private void Localize(Control control, Action<Localization> apply) => _texts.Add((control, apply));

    private static TextBlock Text(double size, FontWeight weight = FontWeight.Normal, string text = "", bool center = false) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
        TextAlignment = center ? TextAlignment.Center : TextAlignment.Start,
        Foreground = new SolidColorBrush(Color.FromRgb(242, 246, 255))
    };

    private static Border Card(params Control[] children)
    {
        var stack = new StackPanel { Spacing = 6 };
        foreach (var child in children)
            stack.Children.Add(child);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(19, 28, 45)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(40, 55, 82)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 8),
            Child = stack
        };
    }

    private static ScrollViewer Scroll(Control content) => new() { Content = content };
}
