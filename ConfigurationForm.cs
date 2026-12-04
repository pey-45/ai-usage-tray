using System.Security.Cryptography;

namespace UsageTray;

internal sealed class ConfigurationForm : Form
{
    private readonly IReadOnlyList<ProviderState> _providers;
    private readonly ListView _list = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, Dock = DockStyle.Top };
    private readonly TextBox _key = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly Label _help = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button _test = new() { Text = "Comprobar conexión", AutoSize = true, Enabled = false };
    private readonly TabPage _providersTab = new("Proveedores") { AutoScroll = true };
    private readonly TableLayoutPanel _providerLayout = new() { Dock = DockStyle.Top, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12), ColumnCount = 1 };
    private readonly List<AlertRule> _alertRules;
    private ProviderPreference? _editing;
    private bool _loading, _edited, _testing;
    private bool _openUsageRequested;
    public bool OpenUsageRequested => _openUsageRequested;
    public void RequestOpenUsage() => _openUsageRequested = true;
    public ConfigurationForm(IReadOnlyList<ProviderState> providers, bool? darkMode, WidgetLayout widgetLayout, bool startWithWindows,
        Action<TrayPreferences, bool> savePreferences, bool alertsEnabled = true, int alertPercent = 80,
        int alertSeconds = 30, bool alertPauseOnHover = true, IReadOnlyList<AlertRule>? alertRules = null,
        Action<ProviderState, IReadOnlyList<AlertRule>, int, bool>? previewAlert = null)
    {
        _providers = providers;
        _alertRules = AlertRuleCatalog.Normalize(alertRules
            ?? AlertRuleCatalog.Defaults(providers.Select(provider => provider.Preference), alertPercent));
        SuspendLayout();
        Text = "Configuración · AI Usage Tray";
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
        var tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = "Secciones de configuración" };
        shell.Controls.Add(tabs, 0, 0);
        tabs.TabPages.Add(_providersTab);
        var appearance = AddPage("Apariencia");
        var theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Tema", Width = 250 };
        theme.Items.AddRange(["Predeterminado de Windows", "Claro", "Oscuro"]);
        theme.SelectedIndex = darkMode switch { true => 2, false => 1, null => 0 };
        appearance.Controls.Add(new Label { Text = "Tema", AutoSize = true });
        appearance.Controls.Add(theme);
        var distribution = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Distribución del widget", Width = 250 };
        distribution.Items.AddRange(["Una fila", "Dos filas"]);
        distribution.SelectedIndex = widgetLayout == WidgetLayout.TwoRows ? 1 : 0;
        appearance.Controls.Add(new Label { Text = "Distribución del widget", AutoSize = true, Margin = new Padding(3, 12, 3, 0) });
        appearance.Controls.Add(distribution);
        var other = AddPage("Otras opciones");
        var startup = new CheckBox { Text = "Arrancar con Windows", AutoSize = true, Checked = startWithWindows };
        other.Controls.Add(startup);

        var alertsPage = AddPage("Avisos");
        alertsPage.Controls.Add(new Label
        {
            Text = "Elige qué límites (Sesión, Semanal, Mensual) de cada proveedor generan un aviso. El aviso aparece junto a la barra de tareas.",
            AutoSize = true,
            MaximumSize = new Size(600, 0),
            Margin = new Padding(0, 0, 0, 10)
        });
        var alerts = new CheckBox
        {
            Text = "Mostrar avisos de límite",
            AutoSize = true,
            Checked = alertsEnabled
        };
        alertsPage.Controls.Add(alerts);
        var alertOptions = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Enabled = alertsEnabled,
            Margin = new Padding(0)
        };
        var alertProviderRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(20, 4, 0, 0)
        };
        alertProviderRow.Controls.Add(new Label { Text = "Proveedor", AutoSize = true, Margin = new Padding(0, 6, 10, 0) });
        var alertProvider = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 240,
            AccessibleName = "Proveedor de avisos"
        };
        foreach (var provider in providers) alertProvider.Items.Add(new ProviderItem(provider));
        alertProviderRow.Controls.Add(alertProvider);
        alertOptions.Controls.Add(alertProviderRow);
        var alertSummary = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(40, 2, 0, 4)
        };
        alertOptions.Controls.Add(alertSummary);
        var alertButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(20, 4, 0, 0)
        };
        var configureAlerts = new Button { Text = "Configurar avisos…", AutoSize = true };
        var testAlert = new Button { Text = "Probar aviso", AutoSize = true, Enabled = false };
        alertButtons.Controls.Add(configureAlerts);
        alertButtons.Controls.Add(testAlert);
        alertOptions.Controls.Add(alertButtons);

        int initialSeconds = alertSeconds > 0 ? alertSeconds : 30;
        bool initialMinutes = initialSeconds >= 60 && initialSeconds % 60 == 0;
        var autoClose = new CheckBox
        {
            Text = "Cerrar el aviso automáticamente",
            AutoSize = true,
            Checked = alertSeconds > 0,
            Margin = new Padding(20, 8, 0, 0)
        };
        alertOptions.Controls.Add(autoClose);
        var durationRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Enabled = autoClose.Checked,
            Margin = new Padding(40, 2, 0, 0)
        };
        durationRow.Controls.Add(new Label { Text = "Después de", AutoSize = true, Margin = new Padding(0, 4, 8, 0) });
        var durationValue = new NumericUpDown
        {
            Minimum = 1,
            Maximum = initialMinutes ? 60 : 3600,
            Value = initialMinutes ? Math.Clamp(initialSeconds / 60, 1, 60) : Math.Clamp(initialSeconds, 1, 3600),
            Width = 64,
            TextAlign = HorizontalAlignment.Right,
            AccessibleName = "Duración del aviso"
        };
        durationRow.Controls.Add(durationValue);
        var durationUnit = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 90,
            AccessibleName = "Unidad de duración"
        };
        durationUnit.Items.AddRange(["segundos", "minutos"]);
        durationUnit.SelectedIndex = initialMinutes ? 1 : 0;
        durationUnit.SelectedIndexChanged += (_, _) =>
        {
            bool minutes = durationUnit.SelectedIndex == 1;
            int value = (int)durationValue.Value;
            durationValue.Maximum = minutes ? 60 : 3600;
            durationValue.Value = minutes
                ? Math.Clamp(Math.Max(1, (int)Math.Round(value / 60d)), 1, 60)
                : Math.Clamp(value * 60, 1, 3600);
        };
        durationRow.Controls.Add(durationUnit);
        alertOptions.Controls.Add(durationRow);

        var pauseOnHover = new CheckBox
        {
            Text = "Pausar el cierre mientras el cursor esté sobre el aviso",
            AutoSize = true,
            Checked = alertPauseOnHover,
            Enabled = autoClose.Checked,
            Margin = new Padding(40, 6, 0, 0)
        };
        alertOptions.Controls.Add(pauseOnHover);
        alertOptions.Controls.Add(new Label
        {
            Text = "Se avisa una vez por límite y se repite tras el reinicio. Haz clic en el aviso para abrir el panel de uso. Desmarca el cierre automático para que permanezca hasta pulsar ✕.",
            AutoSize = true,
            MaximumSize = new Size(600, 0),
            Margin = new Padding(20, 10, 0, 0)
        });
        alertsPage.Controls.Add(alertOptions);
        alerts.CheckedChanged += (_, _) => alertOptions.Enabled = alerts.Checked;
        alertProvider.SelectedIndexChanged += (_, _) => UpdateAlertSummary();
        configureAlerts.Click += (_, _) => ConfigureAlerts();
        testAlert.Click += (_, _) => TestAlert();
        autoClose.CheckedChanged += (_, _) =>
        {
            durationRow.Enabled = autoClose.Checked;
            pauseOnHover.Enabled = autoClose.Checked;
        };
        if (alertProvider.Items.Count > 0) alertProvider.SelectedIndex = 0;
        UpdateAlertSummary();

        int SelectedAlertSeconds() => autoClose.Checked
            ? (durationUnit.SelectedIndex == 1 ? (int)durationValue.Value * 60 : (int)durationValue.Value)
            : 0;

        ProviderState? SelectedAlertProvider() => (alertProvider.SelectedItem as ProviderItem)?.State;

        void UpdateAlertSummary()
        {
            var provider = SelectedAlertProvider();
            if (provider is null)
            {
                alertSummary.Text = "";
                testAlert.Enabled = false;
                return;
            }
            var enabled = _alertRules
                .Where(rule => rule.ProviderId == provider.Definition.Id && rule.Enabled)
                .ToDictionary(rule => rule.Label);
            var labels = AlertRuleCatalog.AvailableLabels(provider).Where(enabled.ContainsKey).ToArray();
            string summary = labels.Length == 0
                ? "Sin avisos configurados."
                : string.Join(" · ", labels.Select(label => $"{label} {enabled[label].Percent} %"));
            if (!provider.Preference.Enabled) summary += " (proveedor desactivado en Proveedores)";
            alertSummary.Text = summary;
            testAlert.Enabled = previewAlert is not null && labels.Length > 0;
        }

        void ConfigureAlerts()
        {
            var provider = SelectedAlertProvider();
            using var dialog = new AlertProviderForm(_providers, _alertRules, alertPercent, provider?.Definition.Id);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            _alertRules.Clear();
            _alertRules.AddRange(dialog.Rules);
            var selectedId = dialog.SelectedProviderId;
            if (selectedId is not null)
            {
                var item = alertProvider.Items.Cast<ProviderItem>()
                    .FirstOrDefault(candidate => candidate.State.Definition.Id == selectedId);
                if (item is not null) alertProvider.SelectedItem = item;
            }
            UpdateAlertSummary();
        }

        void TestAlert()
        {
            var provider = SelectedAlertProvider();
            if (provider is null) return;
            previewAlert?.Invoke(provider,
                _alertRules.Where(rule => rule.ProviderId == provider.Definition.Id).ToArray(),
                SelectedAlertSeconds(), pauseOnHover.Checked);
        }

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
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        _providersTab.Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "Marca los servicios que quieres mostrar y ordénalos con Subir / Bajar.",
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) });
        _list.Columns.Add("Servicio");
        _list.Columns.Add("Estado");
        _list.ClientSizeChanged += (_, _) => FitProviderColumns();
        layout.Controls.Add(_list);
        foreach (var state in providers)
        {
            var preference = new ProviderPreference { Id = state.Preference.Id, Enabled = state.Preference.Enabled,
                ProtectedKey = state.Preference.ProtectedKey };
            _list.Items.Add(new ListViewItem(state.Definition.Name) { Checked = preference.Enabled, Tag = preference })
                .SubItems.Add(state.Definition.NeedsKey && string.IsNullOrEmpty(preference.ProtectedKey) && !state.Reading.IsDemo
                    ? "Sin configurar" : state.Status);
        }
        var order = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 8) };
        foreach (var (text, delta) in new[] { ("Subir", -1), ("Bajar", 1) })
        {
            var button = new Button { Text = text, AutoSize = true };
            button.Click += (_, _) => MoveSelection(delta);
            order.Controls.Add(button);
        }
        layout.Controls.Add(order);
        layout.Controls.Add(_help);
        var credentials = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 10, 0, 4) };
        credentials.ColumnStyles.Add(new(SizeType.AutoSize));
        credentials.ColumnStyles.Add(new(SizeType.Percent, 100));
        credentials.Controls.Add(new Label { Text = "API key", AutoSize = true, Padding = new Padding(0, 4, 12, 0) });
        credentials.Controls.Add(_key);
        layout.Controls.Add(credentials);
        var check = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2 };
        check.ColumnStyles.Add(new(SizeType.AutoSize));
        check.ColumnStyles.Add(new(SizeType.Percent, 100));
        check.Controls.Add(_test);
        check.Controls.Add(_status);
        layout.Controls.Add(check);
        layout.Controls.Add(new Label { AutoSize = true, Dock = DockStyle.Fill,
            Text = "Las claves se guardan cifradas para tu usuario de Windows. Vacía el campo para eliminar una clave.", Margin = new Padding(0, 8, 0, 12) });
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, AutoSize = true, TabIndex = 1 };
        var save = new Button { Text = "Guardar", AutoSize = true, TabIndex = 0 };
        actions.Controls.Add(cancel);
        actions.Controls.Add(save);
        shell.Controls.Add(actions, 0, 1);
        CancelButton = cancel;
        AcceptButton = save;
        _key.TextChanged += (_, _) => { if (!_loading) _edited = true; };
        _list.SelectedIndexChanged += (_, _) => SelectProvider();
        _test.Click += async (_, _) => await TestAsync();
        save.Click += (_, _) =>
        {
            try
            {
                StoreKey();
                var preferences = _list.Items.Cast<ListViewItem>().Select(item => {
                    var p = (ProviderPreference)item.Tag!; p.Enabled = item.Checked; return p;
                }).ToList();
                bool? selectedTheme = theme.SelectedIndex switch { 1 => false, 2 => true, _ => null };
                var selectedLayout = distribution.SelectedIndex == 1 ? WidgetLayout.TwoRows : WidgetLayout.SingleRow;
                savePreferences(new TrayPreferences(preferences, selectedTheme, selectedLayout,
                    alerts.Checked, alertPercent, SelectedAlertSeconds(), pauseOnHover.Checked, _alertRules.ToList()),
                    startup.Checked);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or System.Security.SecurityException)
            { MessageBox.Show(this, "No se pudo guardar la configuración. Comprueba los permisos de tu cuenta de Windows.", Text); }
        };
        _key.Enabled = false;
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
        int service = Math.Min(LogicalToDeviceUnits(175), width / 2);
        if (_list.Columns[0].Width != service) _list.Columns[0].Width = service;
        if (_list.Columns[1].Width != width - service) _list.Columns[1].Width = width - service;
    }

    private void StoreKey()
    {
        if (_edited && _editing is not null) _editing.SetKey(_key.Text);
        _edited = false;
    }

    private void SelectProvider()
    {
        StoreKey();
        if (_list.SelectedItems.Count == 0)
        {
            _editing = null;
            _loading = true;
            _key.Clear();
            _loading = false;
            _key.Enabled = _test.Enabled = false;
            _help.Text = _status.Text = "";
            return;
        }
        _editing = (ProviderPreference)_list.SelectedItems[0].Tag!;
        var definition = Providers.All.Single(p => p.Id == _editing.Id);
        _help.Text = definition.Help;
        _loading = true;
        try { _key.Text = definition.NeedsKey || definition.AcceptsKey ? _editing.ReadKey() : ""; }
        catch (Exception error) when (error is CryptographicException or FormatException)
        { _key.Text = ""; _help.Text += " La clave guardada no se puede leer; introdúcela otra vez."; }
        finally { _loading = false; }
        _key.Enabled = definition.NeedsKey || definition.AcceptsKey;
        _test.Enabled = !_testing;
        _status.Text = "";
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
        StoreKey();
        if (_editing is null) return;
        var preference = new ProviderPreference { Id = _editing.Id, ProtectedKey = _editing.ProtectedKey };
        var item = _list.SelectedItems[0];
        var definition = Providers.All.Single(p => p.Id == preference.Id);
        _testing = true;
        _test.Enabled = false;
        _status.Text = "Consultando…";
        var queries = _providers.Single(provider => provider.Definition.Id == preference.Id).Queries;
        var reading = await queries.ReadAsync(definition, preference);
        if (IsDisposed) return;
        _testing = false;
        _test.Enabled = _editing is not null;
        item.SubItems[1].Text = reading.Error ?? (reading.IsDemo ? "Datos de demo" : "Conectado");
        if (_editing?.Id == preference.Id)
            _status.Text = reading.Error ?? (reading.IsDemo ? "Datos de demo" : "Conexión correcta");
    }

    private sealed record ProviderItem(ProviderState State)
    {
        public override string ToString() => State.Definition.Name;
    }
}
