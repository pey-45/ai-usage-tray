using Microsoft.Win32;
using static UsageTray.NativeMethods;

namespace UsageTray;

internal sealed class TrayApp : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "UsageTray";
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
    // Rutas, fuente de lecturas y clave de inicio: por defecto las reales; las pruebas usan otras.
    private readonly string? _settingsPath;
    private readonly string? _cachePath;
    private readonly string _runKey;
    private readonly Func<ProviderDefinition, Task<ProviderReading>> _source;
    // Costuras de prueba para los diálogos modales (mensajes y configuración).
    internal static Action<string> ShowMessage = text => MessageBox.Show(text, RunValue);
    internal static Func<Form, DialogResult> ShowDialog = form => form.ShowDialog();

    public TrayApp() : this(null)
    {
    }

    internal TrayApp(string? settingsPath, string? cachePath = null,
        Func<ProviderDefinition, Task<ProviderReading>>? source = null, string runKey = RunKey)
    {
        _settingsPath = settingsPath;
        _cachePath = cachePath;
        _source = source ?? ProviderSources.ReadAsync;
        _runKey = runKey;
        TrayPreferences preferences;
        try { preferences = SettingsStore.Load(_settingsPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            preferences = new(SettingsStore.Normalize([]), Language: Localization.Detect());
            ShowMessage(Texts.LoadFailed);
        }
        _language = preferences.Language;
        Localization.SetLanguage(_language);
        UpdateMenuText();
        _darkMode = preferences.DarkMode;
        _widgetLayout = preferences.Layout;
        _alertRules = preferences.EffectiveAlertRules;
        SetProviders(preferences.Providers);
        ReadingCache.Restore(_providers, DateTimeOffset.Now, _cachePath);
        _widget = CreateWidget();
        _panel = new ProviderPanel(() => RefreshAllAsync(), OpenConfiguration, _darkMode);
        BuildMenu();
        HookNotifications();

        _widgetTimer.Tick += OnWidgetTick;
        _refreshTimer.Tick += async (_, _) => await RefreshAllAsync(manual: false);
        Application.Idle += Start;
    }

    internal UsageWidget Widget => _widget;
    internal ProviderPanel Panel => _panel;
    internal ContextMenuStrip Menu => _menu;
    internal NotifyIcon Notification => _notification;
    internal bool Refreshing => _refreshing;
    internal bool Configuring => _configuring;
    internal IReadOnlyList<ProviderState> Providers => _providers;

    internal void OnWidgetTick(object? sender, EventArgs args)
    {
        if (_widget.IsDisposed && !_closing)
            _widget = CreateWidget();
        _widget.UpdatePosition();
    }

    private void BuildMenu()
    {
        _refreshItem.Click += async (_, _) => await RefreshAllAsync();
        _menu.Items.Add(_refreshItem);
        // Leave the menu's input loop before showing a dialog with native popups.
        _settingsItem.Click += (_, _) => _widget.BeginInvoke(OpenConfiguration);
        _menu.Items.Add(_settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _exitItem.Click += (_, _) => ExitThread();
        _menu.Items.Add(_exitItem);
    }

    private void HookNotifications()
    {
        _notification.ContextMenuStrip = _menu;
        _notification.MouseClick += OnNotificationClick;
        _notification.DoubleClick += OnNotificationDoubleClick;
        UsageNotifier.OnActivated(OnToastActivated);
    }

    private void OnNotificationClick(object? sender, MouseEventArgs args)
    {
        if (args.Button == MouseButtons.Left) TogglePanel(fromClick: true);
    }

    private void OnNotificationDoubleClick(object? sender, EventArgs args) => OpenConfiguration();

    private void OnToastActivated()
    {
        // Llega en otro hilo: el widget puede cerrarse o recrearse mientras tanto.
        var widget = _widget;
        try
        {
            if (!_closing && !widget.IsDisposed && widget.IsHandleCreated)
                widget.BeginInvoke(OpenFromNotification);
        }
        catch (InvalidOperationException) { }
    }

    private UsageWidget CreateWidget()
    {
        var widget = new UsageWidget(CurrentWidgetState);
        widget.MouseClick += OnWidgetClick;
        widget.MouseDoubleClick += OnWidgetDoubleClick;
        return widget;
    }

    private void OnWidgetClick(object? sender, MouseEventArgs args)
    {
        if (args.Button == MouseButtons.Left)
            TogglePanel(fromClick: true);
        else if (args.Button == MouseButtons.Right)
            ShowContextMenu(args.Location);
    }

    private async void OnWidgetDoubleClick(object? sender, MouseEventArgs args)
    {
        if (args.Button == MouseButtons.Left)
        {
            _panel.Dismiss();
            await RefreshAllAsync();
        }
    }

    internal WidgetState CurrentWidgetState() =>
        new(VisibleProviders, _darkMode, _widgetLayout, _refreshing, _configuring, _closing);

    internal void ShowContextMenu(Point location)
    {
        _panel.Dismiss();
        // The widget normally leaves focus alone. A context menu needs a foreground owner
        // so WinForms can dismiss it when Windows activates another window.
        SetForegroundWindow(_widget.Handle);
        _menu.Show(_widget, location);
    }

    internal async void Start(object? sender, EventArgs args)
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

    internal void ApplyLanguage(AppLanguage language)
    {
        if (_language == language) return;
        _language = language;
        Localization.SetLanguage(language);
        UpdateMenuText();
        _widget.UpdateReading();
        _panel.Relocalize();
        UpdateDisplay();
    }

    internal void OpenConfiguration()
    {
        if (_configuring) return;
        _configuring = true;
#if DEBUG
        bool showUsage = false;
#endif
        try
        {
            _panel.Dismiss();
            using var runKey = Registry.CurrentUser.OpenSubKey(_runKey);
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
            var result = ShowDialog(form);
#if DEBUG
            showUsage = form.OpenUsageRequested;
#endif
            if (result == DialogResult.OK && saved is not null)
                ApplySavedPreferences(saved);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { ShowMessage(Texts.StartupSettingsFailed); }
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

    internal void ApplySavedPreferences(TrayPreferences saved)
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

    internal void SaveConfiguration(TrayPreferences preferences, bool previousStartup, bool startup)
    {
        if (previousStartup == startup)
        {
            SettingsStore.Save(preferences, _settingsPath);
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(_runKey);
        var oldValue = key.GetValue(RunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var oldKind = oldValue is null ? RegistryValueKind.Unknown : key.GetValueKind(RunValue);
        if (startup) key.SetValue(RunValue, $"\"{Application.ExecutablePath}\"");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
        try { SettingsStore.Save(preferences, _settingsPath); }
        catch
        {
            if (oldValue is null) key.DeleteValue(RunValue, throwOnMissingValue: false);
            else key.SetValue(RunValue, oldValue, oldKind);
            throw;
        }
    }

    internal async Task RefreshAllAsync(bool manual = true)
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
                var reading = await provider.Queries.ReadAsync(provider.Definition, _source);
                if (_closing) return;
                provider.Reading = reading.Error is null ? reading : provider.Reading with { Error = reading.Error, RetryAt = reading.RetryAt };
                if (reading.Error is null) provider.UpdatedAt = DateTimeOffset.Now;
                provider.ScheduleNext(reading, startedAt, DateTimeOffset.Now);
            }));
            if (!_closing && due.Any(provider => provider.Reading.Error is null))
                ReadingCache.Save(_providers, _cachePath);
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

    internal void UpdateDisplay()
    {
        _notification.Visible = VisibleProviders.Length == 0;
        _widget.UpdateReading();
        _panel.UpdateReading(VisibleProviders, _refreshing);
    }

    internal void ShowAlerts()
    {
        // Windows retiene la notificación en pantalla completa o con No molestar.
        if (_configuring) return;
        var notices = _alerts.Check(VisibleProviders, _alertRules, DateTimeOffset.Now);
        if (notices.Count == 0) return;
        UsageNotifier.Show(notices);
    }

    internal void OpenFromNotification()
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

    internal void TogglePanel(bool fromClick = false)
    {
        if (_closing || _configuring) return;
        if (fromClick && _panel.ConsumeDeactivationClick(Cursor.Position)) return;
        if (_panel.Visible) _panel.DismissAnimated();
        else _panel.OpenAt(PanelAnchor);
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
}
