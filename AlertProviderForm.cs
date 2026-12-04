namespace UsageTray;

internal sealed class AlertProviderForm : Form
{
    private readonly List<AlertRule> _rules;
    private readonly int _defaultPercent;
    private readonly ComboBox _providerChoice = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 300,
        AccessibleName = "Proveedor de avisos"
    };
    private readonly FlowLayoutPanel _limitPanel = new()
    {
        Dock = DockStyle.Fill,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoScroll = true
    };
    private readonly List<LimitRow> _rows = [];
    private ProviderState? _editing;
    private bool _loading;

    public AlertProviderForm(IReadOnlyList<ProviderState> providers, IReadOnlyList<AlertRule> rules,
        int defaultPercent, string? selectedProviderId)
    {
        _rules = AlertRuleCatalog.Normalize(rules);
        _defaultPercent = Math.Clamp(defaultPercent, 1, 100);
        SuspendLayout();
        Text = "Avisos por proveedor · AI Usage Tray";
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(470, 340);

        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12)
        };
        shell.ColumnStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.AutoSize));
        shell.RowStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(shell);

        var providerRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 10)
        };
        providerRow.Controls.Add(new Label { Text = "Proveedor", AutoSize = true, Margin = new Padding(0, 6, 10, 0) });
        providerRow.Controls.Add(_providerChoice);
        shell.Controls.Add(providerRow, 0, 0);

        var limits = new GroupBox
        {
            Text = "Límites que generan aviso",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(10, 8, 10, 10)
        };
        limits.Controls.Add(_limitPanel);
        shell.Controls.Add(limits, 0, 1);

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = new Padding(0, 10, 0, 0)
        };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, AutoSize = true, TabIndex = 1 };
        var accept = new Button { Text = "Aceptar", AutoSize = true, TabIndex = 0 };
        actions.Controls.Add(cancel);
        actions.Controls.Add(accept);
        shell.Controls.Add(actions, 0, 2);
        CancelButton = cancel;
        AcceptButton = accept;

        foreach (var provider in providers)
            _providerChoice.Items.Add(new ProviderItem(provider));
        _providerChoice.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            CommitRows();
            SelectProvider();
        };
        accept.Click += (_, _) =>
        {
            CommitRows();
            DialogResult = DialogResult.OK;
            Close();
        };
        Load += (_, _) => SelectInitial(selectedProviderId);
        ResumeLayout(false);
    }

    public IReadOnlyList<AlertRule> Rules => _rules;
    public string? SelectedProviderId => (_providerChoice.SelectedItem as ProviderItem)?.State.Definition.Id;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Switching providers already committed their rows; keep the current one too.
        if (DialogResult == DialogResult.OK) CommitRows();
        base.OnFormClosing(e);
    }

    private void SelectInitial(string? selectedProviderId)
    {
        var items = _providerChoice.Items.Cast<ProviderItem>().ToArray();
        var selected = items.FirstOrDefault(item => item.State.Definition.Id == selectedProviderId)
            ?? items.FirstOrDefault(item => item.State.Preference.Enabled)
            ?? items.FirstOrDefault();
        if (selected is null) return;
        _loading = true;
        _providerChoice.SelectedItem = selected;
        _loading = false;
        SelectProvider();
    }

    private void SelectProvider()
    {
        var selected = _providerChoice.SelectedItem as ProviderItem;
        if (selected is null) return;
        _editing = selected.State;
        _limitPanel.SuspendLayout();
        var oldControls = _limitPanel.Controls.Cast<Control>().ToArray();
        _limitPanel.Controls.Clear();
        foreach (Control control in oldControls) control.Dispose();
        _rows.Clear();

        var labels = AlertRuleCatalog.AvailableLabels(_editing);
        if (labels.Count == 0)
        {
            _limitPanel.Controls.Add(new Label
            {
                Text = "Este proveedor no tiene límites de consumo disponibles.",
                AutoSize = true,
                Margin = new Padding(0, 4, 0, 0)
            });
        }
        foreach (var label in labels)
        {
            var rule = _rules.FirstOrDefault(item =>
                           item.ProviderId == _editing.Definition.Id && item.Label == label)
                       ?? new AlertRule(_editing.Definition.Id, label, false, _defaultPercent);
            var row = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Width = 400,
                Margin = new Padding(0, 4, 0, 4)
            };
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            row.ColumnStyles.Add(new(SizeType.Absolute, 80));
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            var enabled = new CheckBox { Text = label, Checked = rule.Enabled, AutoSize = true, Margin = new Padding(0, 2, 14, 0) };
            var percent = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 100,
                Value = Math.Clamp(rule.Percent, 1, 100),
                Enabled = rule.Enabled,
                Width = 64,
                TextAlign = HorizontalAlignment.Right,
                AccessibleName = $"Umbral de {label}"
            };
            enabled.CheckedChanged += (_, _) => percent.Enabled = enabled.Checked;
            row.Controls.Add(enabled, 0, 0);
            row.Controls.Add(percent, 1, 0);
            row.Controls.Add(new Label { Text = "%", AutoSize = true, Margin = new Padding(6, 4, 0, 0) }, 2, 0);
            _limitPanel.Controls.Add(row);
            _rows.Add(new LimitRow(label, enabled, percent));
        }
        _limitPanel.ResumeLayout(true);
    }

    private void CommitRows()
    {
        if (_editing is null) return;
        foreach (var row in _rows)
        {
            var rule = new AlertRule(_editing.Definition.Id, row.Label, row.Enabled.Checked, (int)row.Percent.Value);
            int existing = _rules.FindIndex(item =>
                item.ProviderId == rule.ProviderId && item.Label == rule.Label);
            if (existing >= 0) _rules[existing] = rule;
            else _rules.Add(rule);
        }
    }

    private sealed record LimitRow(string Label, CheckBox Enabled, NumericUpDown Percent);
    private sealed record ProviderItem(ProviderState State)
    {
        public override string ToString() => State.Definition.Name;
    }
}
