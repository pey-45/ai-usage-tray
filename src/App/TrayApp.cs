using Microsoft.Win32;
using static UsageTray.NativeMethods;

namespace UsageTray;

internal sealed partial class TrayApp : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "UsageTray";
    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private UsageWidget _widget;
    private readonly TrayContextMenu _menu = new() { ShowImageMargin = false, ShowCheckMargin = false };
    private readonly ToolStripMenuItem _refreshItem = new();
    private readonly ToolStripMenuItem _settingsItem = new();
    private readonly ToolStripMenuItem _exitItem = new();
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 1_000 };
    private readonly System.Windows.Forms.Timer _widgetTimer = new() { Interval = 500 };
    private List<ProviderState> _providers = [];
    private ProviderState[] VisibleProviders => _providers.Where(p => p.Preference.Enabled).ToArray();
    private readonly NotifyIcon _notification = new() { Icon = SystemIcons.Application, Text = "AI Usage Tray" };
    private readonly UsageAlertTracker _alerts = new();
    private IReadOnlyList<AlertRule> _alertRules = [];
    private bool _refreshAgain;
    private readonly ProviderPanel _panel;
#if DEBUG
    // Acción del clic en la notificación mientras la configuración muestra una vista previa.
    private Action? _previewOpen;
#endif
    private bool _refreshing;
    private bool _configuring;
    private bool _closing;
    private bool? _darkMode;
    private WidgetLayout _widgetLayout;
    private AppLanguage _language;

    public TrayApp()
    {
        TrayPreferences preferences;
        try { preferences = SettingsStore.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            preferences = new(SettingsStore.Normalize([]), Language: Localization.Detect());
            MessageBox.Show(Texts.LoadFailed, RunValue);
        }
        _language = preferences.Language;
        Localization.SetLanguage(_language);
        UpdateMenuText();
        _darkMode = preferences.DarkMode;
        _widgetLayout = preferences.Layout;
        _alertRules = preferences.EffectiveAlertRules;
        SetProviders(preferences.Providers);
        ReadingCache.Restore(_providers, DateTimeOffset.Now);
        _widget = CreateWidget();
        _panel = new ProviderPanel(() => RefreshAllAsync(), OpenConfiguration, _darkMode);
        _refreshItem.Click += async (_, _) => await RefreshAllAsync();
        _menu.Items.Add(_refreshItem);
        // Leave the menu's input loop before showing a dialog with native popups.
        _settingsItem.Click += (_, _) => _widget.BeginInvoke(OpenConfiguration);
        _menu.Items.Add(_settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _exitItem.Click += (_, _) => ExitThread();
        _menu.Items.Add(_exitItem);
        _notification.ContextMenuStrip = _menu;
        _notification.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left) TogglePanel(fromClick: true);
        };
        _notification.DoubleClick += (_, _) => OpenConfiguration();
        UsageNotifier.OnActivated(() =>
        {
            // Llega en otro hilo: el widget puede cerrarse o recrearse mientras tanto.
            var widget = _widget;
            try
            {
                if (!_closing && !widget.IsDisposed && widget.IsHandleCreated)
                    widget.BeginInvoke(OpenFromNotification);
            }
            catch (InvalidOperationException) { }
        });

        _widgetTimer.Tick += (_, _) =>
        {
            if (_widget.IsDisposed && !_closing)
                _widget = CreateWidget();
            _widget.UpdatePosition();
        };
        _refreshTimer.Tick += async (_, _) => await RefreshAllAsync(manual: false);
        Application.Idle += Start;
    }

    private UsageWidget CreateWidget()
    {
        var widget = new UsageWidget(this);
        widget.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
                TogglePanel(fromClick: true);
            else if (args.Button == MouseButtons.Right)
                ShowContextMenu(args.Location);
        };
        widget.MouseDoubleClick += async (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                _panel.Dismiss();
                await RefreshAllAsync();
            }
        };
        return widget;
    }

    private void ShowContextMenu(Point location)
    {
        _panel.Dismiss();
        // The widget normally leaves focus alone. A context menu needs a foreground owner
        // so WinForms can dismiss it when Windows activates another window.
        SetForegroundWindow(_widget.Handle);
        _menu.Show(_widget, location);
    }

    private async void Start(object? sender, EventArgs args)
    {
        Application.Idle -= Start;
        _widget.UpdatePosition();
        _panel.UpdateReading(VisibleProviders, _refreshing);
        _panel.Prepare(PanelAnchor);
        _widgetTimer.Start();
        _refreshTimer.Start();
        await RefreshAllAsync();
    }

    private void SetProviders(List<ProviderPreference> preferences)
    {
        _providers = preferences.Select(p => new ProviderState(ProviderSources.All.Single(d => d.Id == p.Id), p)).ToList();
    }

    private void UpdateMenuText()
    {
        _refreshItem.Text = Texts.RefreshNow;
        _settingsItem.Text = Texts.SettingsMenu;
        _exitItem.Text = Texts.Exit;
    }

    private void ApplyLanguage(AppLanguage language)
    {
        if (_language == language) return;
        _language = language;
        Localization.SetLanguage(language);
        UpdateMenuText();
        _widget.UpdateReading();
        _panel.Relocalize();
        UpdateDisplay();
    }

    private void OpenConfiguration()
    {
        if (_configuring) return;
        _configuring = true;
#if DEBUG
        bool showUsage = false;
#endif
        try
        {
            _panel.Dismiss();
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKey);
            bool startWithWindows = runKey?.GetValue(RunValue) is not null;
            TrayPreferences? saved = null;
            using var form = new ConfigurationForm(_providers, _darkMode, _widgetLayout, startWithWindows, (preferences, start) => {
                SaveConfiguration(preferences, startWithWindows, start);
                saved = preferences;
            }, _alertRules, _language
#if DEBUG
                , PreviewAlert
#endif
            );
            var result = form.ShowDialog();
#if DEBUG
            showUsage = form.OpenUsageRequested;
#endif
            if (result == DialogResult.OK && saved is not null)
            {
                _darkMode = saved.DarkMode;
                _panel.SetTheme(_darkMode);
                _widgetLayout = saved.Layout;
                _alertRules = saved.EffectiveAlertRules;
                ApplyLanguage(saved.Language);
                var previous = _providers;
                _providers = saved.Providers.Select(preference => {
                    var old = previous.First(p => p.Definition.Id == preference.Id);
                    // Keep in-flight results and rate-limit blocks.
                    old.Preference.Enabled = preference.Enabled;
                    old.Preference.AlertsEnabled = preference.AlertsEnabled;
                    return old;
                }).ToList();
                UpdateDisplay();
                _ = RefreshAllAsync();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { MessageBox.Show(Texts.StartupSettingsFailed, RunValue); }
        finally
        {
            _configuring = false;
#if DEBUG
            _previewOpen = null;
#endif
        }
#if DEBUG
        if (showUsage && !_closing) TogglePanel();
#endif
    }

    private static void SaveConfiguration(TrayPreferences preferences, bool previousStartup, bool startup)
    {
        if (previousStartup == startup)
        {
            SettingsStore.Save(preferences);
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        var oldValue = key.GetValue(RunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var oldKind = oldValue is null ? RegistryValueKind.Unknown : key.GetValueKind(RunValue);
        if (startup) key.SetValue(RunValue, $"\"{Application.ExecutablePath}\"");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
        try { SettingsStore.Save(preferences); }
        catch
        {
            if (oldValue is null) key.DeleteValue(RunValue, throwOnMissingValue: false);
            else key.SetValue(RunValue, oldValue, oldKind);
            throw;
        }
    }

    private async Task RefreshAllAsync(bool manual = true)
    {
        if (_closing) return;
        if (_refreshing) { _refreshAgain |= manual; return; }
        // También se consultan los proveedores no mostrados, para que al activarlos ya estén al día.
        // Una actualización manual solo adelanta los visibles.
        var due = _providers.Where(provider => provider.ShouldRead(DateTimeOffset.Now,
            manual && provider.Preference.Enabled)).ToArray();
        if (due.Length == 0) return;

        _refreshing = true;
        try
        {
            UpdateDisplay();
            await Task.WhenAll(due.Select(async provider => {
                var startedAt = DateTimeOffset.Now;
                var reading = await provider.Queries.ReadAsync(provider.Definition);
                if (_closing) return;
                provider.Reading = reading.Error is null ? reading : provider.Reading with { Error = reading.Error, RetryAt = reading.RetryAt };
                if (reading.Error is null) provider.UpdatedAt = DateTimeOffset.Now;
                provider.ScheduleNext(reading, startedAt, DateTimeOffset.Now);
            }));
            if (!_closing && due.Any(provider => provider.Reading.Error is null))
                ReadingCache.Save(_providers);
        }
        finally
        {
            _refreshing = false;
            if (!_closing)
            {
                UpdateDisplay();
                ShowAlerts();
                if (_refreshAgain) { _refreshAgain = false; _ = RefreshAllAsync(); }
            }
        }
    }

    private void UpdateDisplay()
    {
        _notification.Visible = VisibleProviders.Length == 0;
        _widget.UpdateReading();
        _panel.UpdateReading(VisibleProviders, _refreshing);
    }

    private void ShowAlerts()
    {
        // Windows retiene la notificación en pantalla completa o con No molestar.
        if (_configuring) return;
        var notices = _alerts.Check(VisibleProviders, _alertRules, DateTimeOffset.Now);
        if (notices.Count == 0) return;
        UsageNotifier.Show(notices);
    }

    private void OpenFromNotification()
    {
        if (_closing) return;
        if (_configuring)
        {
#if DEBUG
            _previewOpen?.Invoke();
#endif
            return;
        }
        _panel.OpenAt(PanelAnchor);
    }

#if DEBUG
    private void PreviewAlert(ProviderState provider, IReadOnlyList<AlertRule> rules, Action open)
    {
        var now = DateTimeOffset.Now;
        var details = new List<UsageAlertDetail>();
        foreach (var rule in rules)
        {
            var metric = provider.Reading.Metrics.FirstOrDefault(item =>
                AlertRuleCatalog.AlertWindow(provider.Definition.Id, item) == rule.Window);
            int actual = metric?.Percent is { } percent ? (int)Math.Round(percent) : 0;
            int shown = Math.Clamp(Math.Max(rule.Percent, actual), rule.Percent, 100);
            details.Add(new(rule.Window, $"{shown}%", metric?.ResetAt));
        }
        _previewOpen = open;
        UsageNotifier.Show([new(provider.Definition.Name, details)]);
    }
#endif

    private Rectangle PanelAnchor => _widget.Visible ? _widget.Bounds : new Rectangle(Cursor.Position, Size.Empty);

    private void TogglePanel(bool fromClick = false)
    {
        if (_closing || _configuring) return;
        if (fromClick && _panel.ConsumeDeactivationClick(Cursor.Position)) return;
        if (_panel.Visible) _panel.DismissAnimated();
        else _panel.OpenAt(PanelAnchor);
    }

    private static Color UsageColor(double percent, bool dark) => percent switch
    {
        >= 90 => dark ? Color.LightCoral : Color.Firebrick,
        >= 75 => dark ? Color.Gold : Color.SaddleBrown,
        _ => dark ? Color.LightGreen : Color.DarkGreen,
    };

    private static bool IsDarkTaskbarTheme()
    {
        using var theme = Registry.CurrentUser.OpenSubKey(ThemeKey);
        return (theme?.GetValue("SystemUsesLightTheme") ?? theme?.GetValue("AppsUseLightTheme")) is 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closing)
        {
            _closing = true;
            Application.Idle -= Start;
            _refreshTimer.Dispose();
            _widgetTimer.Dispose();
            _panel.Dispose();
            _widget.Dispose();
            _notification.Dispose();
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class TrayContextMenu : ContextMenuStrip
    {
        private const int ToolWindow = 0x80;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                // Keep the popup menu out of the taskbar and Alt+Tab even when owned by a tool window on Shell_TrayWnd.
                parameters.ExStyle |= ToolWindow;
                return parameters;
            }
        }
    }

}
