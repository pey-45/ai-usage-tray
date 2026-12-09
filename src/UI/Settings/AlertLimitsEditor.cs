namespace UsageTray;

internal sealed class AlertLimitsEditor : GroupBox
{
    private readonly List<AlertRule> _alertRules;
    private readonly CheckBox _receiveAlerts = new() { AutoSize = true };
    private readonly TableLayoutPanel _alertRowsLayout = new() { AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 3,
        Margin = new Padding(20, 0, 0, 0) };
    private readonly List<LimitRow> _alertRows = [];
    private ProviderPreference? _preference;

    public event Action? Changed;

    public AlertLimitsEditor(List<AlertRule> rules)
    {
        _alertRules = rules;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Padding = new Padding(10, 8, 10, 10);
        Margin = new Padding(0, 8, 0, 0);
        Visible = false;
        _receiveAlerts.Text = Texts.ReceiveAlerts;

        var editor = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 1
        };
        editor.Controls.Add(_receiveAlerts);
        _alertRowsLayout.ColumnStyles.Add(new(SizeType.AutoSize));
        _alertRowsLayout.ColumnStyles.Add(new(SizeType.AutoSize));
        _alertRowsLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        editor.Controls.Add(_alertRowsLayout);
        Controls.Add(editor);
        _receiveAlerts.CheckedChanged += (_, _) =>
        {
            if (_preference is not { } preference || preference.AlertsEnabled == _receiveAlerts.Checked)
                return;
            preference.AlertsEnabled = _receiveAlerts.Checked;
            Commit();
        };
    }

    public void ShowProvider(ProviderPreference? preference, string? providerName)
    {
        _preference = preference;
        Visible = preference is not null;

        _alertRowsLayout.SuspendLayout();
        _alertRows.Clear();
        foreach (var control in _alertRowsLayout.Controls.Cast<Control>().ToArray())
            control.Dispose();
        _alertRowsLayout.RowCount = 0;
        if (preference is not null && providerName is not null)
        {
            Text = Texts.AlertsFor(providerName);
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
                    Commit();
                };
                percent.ValueChanged += (_, _) => Commit();
                int row = _alertRowsLayout.RowCount++;
                _alertRowsLayout.Controls.Add(enabled, 0, row);
                _alertRowsLayout.Controls.Add(percent, 1, row);
                _alertRowsLayout.Controls.Add(new Label { Text = "%", AutoSize = true, Margin = new Padding(6, 6, 0, 0) }, 2, row);
                _alertRows.Add(new(window, enabled, percent));
            }
        }
        _alertRowsLayout.ResumeLayout(true);
        UpdateAlertEditor();
        Changed?.Invoke();
    }

    public void Commit()
    {
        if (_preference is not { } preference) return;
        string id = preference.Id;
        foreach (var row in _alertRows)
        {
            var rule = new AlertRule(id, row.Window, row.Enabled.Checked, (int)row.Percent.Value);
            int existing = _alertRules.FindIndex(candidate => candidate.ProviderId == id && candidate.Window == row.Window);
            if (existing >= 0) _alertRules[existing] = rule;
            else _alertRules.Add(rule);
        }
        UpdateAlertEditor();
        Changed?.Invoke();
    }

    public bool HasEnabledRows => _alertRows.Any(row => row.Enabled.Checked);

    private void UpdateAlertEditor() => _alertRowsLayout.Enabled = _preference?.AlertsEnabled == true;

    private sealed record LimitRow(string Window, CheckBox Enabled, NumericUpDown Percent);
}
