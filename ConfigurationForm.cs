namespace UsageTray;

internal sealed class ConfigurationForm : Form
{
    private readonly IReadOnlyList<ProviderState> _providers;
    private readonly ListView _list = CreateProviderList();
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(420, 0),
        Margin = new Padding(8, 0, 0, 0) };
    private readonly LinkLabel _test = new() { AutoSize = true, Enabled = false, Margin = new Padding(0) };
    private readonly TabPage _providersTab = new() { AutoScroll = true };
    private readonly TableLayoutPanel _providerLayout = CreateProviderLayout();
    private readonly GroupBox _alertLimits = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Dock = DockStyle.Top, Padding = new Padding(10, 8, 10, 10), Margin = new Padding(0, 8, 0, 0), Visible = false };
    private readonly CheckBox _receiveAlerts = new() { AutoSize = true };
    private readonly TableLayoutPanel _alertRowsLayout = new() { AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 3,
        Margin = new Padding(20, 0, 0, 0) };
    private readonly List<AlertRule> _alertRules;
    private readonly List<LimitRow> _alertRows = [];
    private ListViewItem? _editingItem;
    private bool _testing;
#if DEBUG
    private readonly Button _testAlert = new() { AutoSize = true, Enabled = false,
        Margin = new Padding(0, 8, 0, 0) };
    private readonly Action<ProviderState, IReadOnlyList<AlertRule>, Action>? _previewAlert;
    public bool OpenUsageRequested { get; private set; }
#endif

    public ConfigurationForm(IReadOnlyList<ProviderState> providers, bool? darkMode, WidgetLayout widgetLayout, bool startWithWindows,
        Action<TrayPreferences, bool> savePreferences, IReadOnlyList<AlertRule>? alertRules = null,
        AppLanguage? language = null
#if DEBUG
        , Action<ProviderState, IReadOnlyList<AlertRule>, Action>? previewAlert = null
#endif
        )
    {
        _providers = providers;
        _alertRules = alertRules is null
            ? AlertRuleCatalog.Defaults(providers.Select(provider => provider.Preference))
            : [.. alertRules];
#if DEBUG
        _previewAlert = previewAlert;
#endif
        SuspendLayout();
        Text = Texts.SettingsTitle;
        _providersTab.Text = Texts.ProvidersTab;
        _test.Text = Texts.CheckConnection;
        _receiveAlerts.Text = Texts.ReceiveAlerts;
#if DEBUG
        _testAlert.Text = Texts.TestAlert;
#endif
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.Manual;
        Location = Screen.FromPoint(Cursor.Position).WorkingArea.Location;
        ClientSize = new Size(650, 420);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(12) };
        shell.ColumnStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(shell);
        var tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = Texts.SettingsSections };
        shell.Controls.Add(tabs, 0, 0);
        tabs.TabPages.Add(_providersTab);
        var appearance = AddPage(Texts.AppearanceTab);
        var theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = Texts.Theme, Width = 250 };
        theme.Items.AddRange([Texts.WindowsDefault, Texts.Light, Texts.Dark]);
        theme.SelectedIndex = darkMode switch { true => 2, false => 1, null => 0 };
        appearance.Controls.Add(new Label { Text = Texts.Theme, AutoSize = true });
        appearance.Controls.Add(theme);
        var distribution = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = Texts.WidgetLayout, Width = 250 };
        distribution.Items.AddRange([Texts.OneRow, Texts.TwoRows]);
        distribution.SelectedIndex = widgetLayout == WidgetLayout.TwoRows ? 1 : 0;
        appearance.Controls.Add(new Label { Text = Texts.WidgetLayout, AutoSize = true, Margin = new Padding(3, 12, 3, 0) });
        appearance.Controls.Add(distribution);
        var other = AddPage(Texts.OtherOptionsTab);
        var languageSelector = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = Texts.Language, Width = 250 };
        languageSelector.Items.AddRange(["Español", "English"]);
        languageSelector.SelectedIndex = (language ?? Localization.Language) == AppLanguage.Spanish ? 0 : 1;
        other.Controls.Add(new Label { Text = Texts.Language, AutoSize = true });
        other.Controls.Add(languageSelector);
        var startup = new CheckBox { Text = Texts.StartWithWindows, AutoSize = true, Checked = startWithWindows,
            Margin = new Padding(3, 12, 3, 0) };
        other.Controls.Add(startup);

        FlowLayoutPanel AddPage(string title)
        {
            var page = new TabPage(title);
            var content = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), AutoScroll = true,
                FlowDirection = FlowDirection.TopDown, WrapContents = false };
            page.Controls.Add(content);
            tabs.TabPages.Add(page);
            return content;
        }

        var layout = _providerLayout;
        _providersTab.Controls.Add(layout);
        layout.Controls.Add(new Label { Text = Texts.ProvidersHelp,
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) });
        _list.Columns.Add(Texts.ServiceColumn);
        _list.Columns.Add(Texts.StatusColumn);
        _list.Columns.Add(Texts.AlertsColumn);
        _list.ClientSizeChanged += (_, _) => FitProviderColumns();
        layout.Controls.Add(_list);
        foreach (var state in providers)
        {
            var preference = new ProviderPreference { Id = state.Preference.Id, Enabled = state.Preference.Enabled,
                AlertsEnabled = state.Preference.AlertsEnabled };
            var item = _list.Items.Add(new ListViewItem(state.Definition.Name) { Checked = preference.Enabled, Tag = preference });
            item.SubItems.Add(state.Status);
            item.SubItems.Add("");
            UpdateAlertSummary(item);
        }
        var order = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0),
            WrapContents = false };
        foreach (var (text, delta) in new[] { (Texts.MoveUp, -1), (Texts.MoveDown, 1) })
        {
            var button = new Button { Text = text, AutoSize = true };
            button.Click += (_, _) => MoveSelection(delta);
            order.Controls.Add(button);
        }
        layout.Controls.Add(order);
        var check = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(3, 6, 0, 0),
            WrapContents = false };
        check.Controls.Add(_test);
        check.Controls.Add(_status);
        layout.Controls.Add(check);
        BuildAlertEditor();
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = Texts.Cancel, DialogResult = DialogResult.Cancel, AutoSize = true, TabIndex = 1 };
        var save = new Button { Text = Texts.Save, AutoSize = true, TabIndex = 0 };
        actions.Controls.Add(cancel);
        actions.Controls.Add(save);
        shell.Controls.Add(actions, 0, 1);
        CancelButton = cancel;
        AcceptButton = save;
        _list.SelectedIndexChanged += (_, _) => SelectProvider();
        _test.LinkClicked += async (_, _) => await TestAsync();
        save.Click += (_, _) =>
        {
            try
            {
                CommitAlertRows();
                var preferences = _list.Items.Cast<ListViewItem>().Select(item => {
                    var p = (ProviderPreference)item.Tag!; p.Enabled = item.Checked; return p;
                }).ToList();
                bool? selectedTheme = theme.SelectedIndex switch { 1 => false, 2 => true, _ => null };
                var selectedLayout = distribution.SelectedIndex == 1 ? WidgetLayout.TwoRows : WidgetLayout.SingleRow;
                var selectedLanguage = languageSelector.SelectedIndex == 0 ? AppLanguage.Spanish : AppLanguage.English;
                savePreferences(new TrayPreferences(preferences, selectedTheme, selectedLayout, _alertRules.ToList(),
                    selectedLanguage), startup.Checked);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { MessageBox.Show(this, Texts.SaveFailed, Text); }
        };
        ResumeLayout(false);
    }

    protected override void OnLoad(EventArgs e)
    {
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(LogicalToDeviceUnits(500), area.Width),
            Math.Min(LogicalToDeviceUnits(350), area.Height));
        Width = Math.Min(Width, area.Width);
        PerformLayout();
        _providersTab.Parent!.PerformLayout();
        _providersTab.PerformLayout();
        if (_list.Items.Count > 0)
        {
            _list.Items[0].Selected = true;
            _list.Items[0].Focused = true;
            FitProviderRows();
        }

        int chromeHeight = Height - _providersTab.ClientSize.Height;
        int contentHeight = _providerLayout.GetPreferredSize(new Size(_providersTab.ClientSize.Width, 0)).Height;
        Height = Math.Min(area.Height, Math.Max(MinimumSize.Height,
            chromeHeight + contentHeight + LogicalToDeviceUnits(48)));
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        base.OnLoad(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        // Read native row sizes after the DPI change has reached the child controls.
        BeginInvoke(FitProviderRows);
    }

    private static ListView CreateProviderList() => new() { View = View.Details, CheckBoxes = true, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, Dock = DockStyle.Top };

    private static TableLayoutPanel CreateProviderLayout()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), ColumnCount = 1 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        return layout;
    }

    private void FitProviderRows()
    {
        if (_list.Items.Count == 0 || !_list.IsHandleCreated) return;
        FitProviderColumns();
        var lastRow = _list.Items[^1].Bounds;
        int hiddenRows = _list.TopItem?.Index ?? 0;
        _list.Height = lastRow.Bottom + hiddenRows * lastRow.Height + (_list.Height - _list.ClientSize.Height);
    }

    private void FitProviderColumns()
    {
        int width = _list.ClientSize.Width;
        if (width <= 0) return;
        int service = Math.Min(LogicalToDeviceUnits(155), width / 3);
        int alerts = Math.Min(LogicalToDeviceUnits(170), width / 3);
        int status = width - service - alerts;
        if (_list.Columns[0].Width != service) _list.Columns[0].Width = service;
        if (_list.Columns[1].Width != status) _list.Columns[1].Width = status;
        if (_list.Columns[2].Width != alerts) _list.Columns[2].Width = alerts;
    }

    private void BuildAlertEditor()
    {
        var editor = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 1
        };
        editor.Controls.Add(_receiveAlerts);
        _alertRowsLayout.ColumnStyles.Add(new(SizeType.AutoSize));
        _alertRowsLayout.ColumnStyles.Add(new(SizeType.AutoSize));
        _alertRowsLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        editor.Controls.Add(_alertRowsLayout);
        _alertLimits.Controls.Add(editor);
        _providerLayout.Controls.Add(_alertLimits);
        _receiveAlerts.CheckedChanged += (_, _) =>
        {
            if (_editingItem?.Tag is not ProviderPreference preference || preference.AlertsEnabled == _receiveAlerts.Checked)
                return;
            preference.AlertsEnabled = _receiveAlerts.Checked;
            CommitAlertRows();
        };
#if DEBUG
        _providerLayout.Controls.Add(_testAlert);
        _testAlert.Click += (_, _) =>
        {
            if (_editingItem?.Tag is not ProviderPreference { AlertsEnabled: true } preference) return;
            CommitAlertRows();
            var provider = GetProvider(preference.Id);
            var rules = _alertRules.Where(rule => rule.ProviderId == preference.Id && rule.Enabled).ToArray();
            if (rules.Length > 0) _previewAlert?.Invoke(provider, rules, () =>
            {
                OpenUsageRequested = true;
                BeginInvoke(Close);
            });
        };
#endif
    }

    private ProviderState GetProvider(string id) => _providers.Single(provider => provider.Definition.Id == id);

    private void SelectProvider()
    {
        CommitAlertRows();
        _editingItem = _list.SelectedItems.Count == 0 ? null : _list.SelectedItems[0];
        var preference = (ProviderPreference?)_editingItem?.Tag;
        var definition = preference is null ? null : GetProvider(preference.Id).Definition;
        _status.Text = "";
        _test.Enabled = preference is not null && !_testing;
        _alertLimits.Visible = preference is not null;

        _alertRowsLayout.SuspendLayout();
        _alertRows.Clear();
        foreach (var control in _alertRowsLayout.Controls.Cast<Control>().ToArray())
            control.Dispose();
        _alertRowsLayout.RowCount = 0;
        if (preference is not null && definition is not null)
        {
            _alertLimits.Text = Texts.AlertsFor(definition.Name);
            _receiveAlerts.Checked = preference.AlertsEnabled;
            foreach (var window in AlertRuleCatalog.AvailableWindows(preference.Id))
            {
                var rule = _alertRules.Find(rule => rule.ProviderId == preference.Id && rule.Window == window);
                string label = Texts.Window(window);
                var enabled = new CheckBox { Text = label, Checked = rule?.Enabled == true, AutoSize = true,
                    Margin = new Padding(0, 5, 14, 0) };
                var percent = new NumericUpDown
                {
                    Minimum = 1, Maximum = 100, Value = rule?.Percent ?? AlertRuleCatalog.DefaultPercent,
                    Enabled = enabled.Checked, Width = 64, TextAlign = HorizontalAlignment.Right,
                    AccessibleName = Texts.ThresholdFor(label)
                };
                enabled.CheckedChanged += (_, _) =>
                {
                    percent.Enabled = enabled.Checked;
                    CommitAlertRows();
                };
                percent.ValueChanged += (_, _) => CommitAlertRows();
                int row = _alertRowsLayout.RowCount++;
                _alertRowsLayout.Controls.Add(enabled, 0, row);
                _alertRowsLayout.Controls.Add(percent, 1, row);
                _alertRowsLayout.Controls.Add(new Label { Text = "%", AutoSize = true, Margin = new Padding(6, 6, 0, 0) }, 2, row);
                _alertRows.Add(new(window, enabled, percent));
            }
        }
        _alertRowsLayout.ResumeLayout(true);
        UpdateAlertEditor();
    }

    private void UpdateAlertEditor()
    {
        bool receiving = _editingItem?.Tag is ProviderPreference { AlertsEnabled: true };
        _alertRowsLayout.Enabled = receiving;
#if DEBUG
        _testAlert.Enabled = _previewAlert is not null && receiving && _alertRows.Any(row => row.Enabled.Checked);
#endif
    }

    private void CommitAlertRows()
    {
        if (_editingItem is not { } item) return;
        string id = ((ProviderPreference)item.Tag!).Id;
        foreach (var row in _alertRows)
        {
            var rule = new AlertRule(id, row.Window, row.Enabled.Checked, (int)row.Percent.Value);
            int existing = _alertRules.FindIndex(candidate => candidate.ProviderId == id && candidate.Window == row.Window);
            if (existing >= 0) _alertRules[existing] = rule;
            else _alertRules.Add(rule);
        }
        UpdateAlertSummary(item);
        UpdateAlertEditor();
    }

    private void UpdateAlertSummary(ListViewItem item)
    {
        var preference = (ProviderPreference)item.Tag!;
        if (!preference.AlertsEnabled)
        {
            item.SubItems[2].Text = Texts.DisabledSummary;
            return;
        }
        var active = _alertRules.Where(rule => rule.ProviderId == preference.Id && rule.Enabled)
            .ToDictionary(rule => rule.Window);
        var summary = AlertRuleCatalog.AvailableWindows(preference.Id).Where(active.ContainsKey)
            .Select(window => $"{Texts.WindowTag(window)} {active[window].Percent}%");
        string text = string.Join(" · ", summary);
        item.SubItems[2].Text = text.Length == 0 ? Texts.DisabledSummary : text;
    }

    private void MoveSelection(int delta)
    {
        if (_list.SelectedIndices.Count == 0) return;
        int index = _list.SelectedIndices[0], target = index + delta;
        if (target < 0 || target >= _list.Items.Count) return;
        var item = _list.Items[index];
        _list.Items.RemoveAt(index);
        _list.Items.Insert(target, item);
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
    }

    private async Task TestAsync()
    {
        if (_editingItem is not { } item || _testing) return;
        var preference = (ProviderPreference)item.Tag!;
        var provider = GetProvider(preference.Id);
        // A background refresh or a rate-limit block says nothing about the connection; don't mark it as failed.
        var now = DateTimeOffset.Now;
        if (provider.Queries.IsBlocked(now))
        {
            _status.Text = new ProviderError(ErrorCode.Limited, provider.Definition.Name,
                RetryAt: provider.Queries.BlockedUntil).Message;
            return;
        }
        if (provider.Queries.InProgress)
        {
            _status.Text = Texts.QueryInProgress;
            return;
        }
        _testing = true;
        _test.Enabled = false;
        _status.Text = Texts.Checking;
        ProviderReading reading;
        try
        {
            reading = await provider.Queries.ReadAsync(provider.Definition);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                          or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            reading = new([], new ProviderError(ErrorCode.CheckFailed));
        }
        finally
        {
            _testing = false;
            if (!IsDisposed && !Disposing)
                _test.Enabled = _editingItem is not null;
        }

        if (IsDisposed || Disposing) return;
        item.SubItems[1].Text = ProviderState.ConnectionStatus(reading, read: true);
        if (_editingItem == item)
            _status.Text = reading.Error is { } error ? Texts.NotConnectedWith(error.Message) : Texts.Connected;
    }

    private sealed record LimitRow(string Window, CheckBox Enabled, NumericUpDown Percent);
}
