using System.Security.Cryptography;

namespace UsageTray;

internal sealed class ProvidersForm : Form
{
    private readonly IReadOnlyList<ProviderState> _providers;
    private readonly ListView _list = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, Dock = DockStyle.Fill };
    private readonly TextBox _key = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly Label _help = new() { AutoSize = true, MaximumSize = new Size(590, 0) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(410, 0) };
    private readonly Button _test = new() { Text = "Comprobar conexión", AutoSize = true };
    private ProviderPreference? _editing;
    private bool _loading, _edited, _testing;
    public List<ProviderPreference> Preferences { get; private set; } = [];

    public ProvidersForm(IReadOnlyList<ProviderState> providers, Action<List<ProviderPreference>>? savePreferences = null)
    {
        _providers = providers;
        Text = "Proveedores · AI Usage Tray";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(650, 490);
        MinimumSize = new Size(640, 500);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 8 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        for (int i = 2; i < 8; i++) layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "Marca los servicios que quieres mostrar y ordénalos con Subir / Bajar.", AutoSize = true, Margin = new Padding(0, 0, 0, 10) });
        _list.Columns.Add("Servicio", 175);
        _list.Columns.Add("Estado", 395);
        layout.Controls.Add(_list);
        foreach (var state in providers)
        {
            var preference = new ProviderPreference { Id = state.Preference.Id, Enabled = state.Preference.Enabled,
                ProtectedKey = state.Preference.ProtectedKey };
            _list.Items.Add(new ListViewItem(state.Definition.Name) { Checked = preference.Enabled, Tag = preference })
                .SubItems.Add(state.Definition.NeedsKey && string.IsNullOrEmpty(preference.ProtectedKey) ? "Sin configurar" : state.Status);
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
        var check = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        check.Controls.Add(_test);
        check.Controls.Add(_status);
        layout.Controls.Add(check);
        layout.Controls.Add(new Label { AutoSize = true, Text = "Las claves se guardan cifradas para tu usuario de Windows. Vacía el campo para eliminar una clave.", MaximumSize = new Size(590, 0), Margin = new Padding(0, 8, 0, 12) });
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "Guardar", AutoSize = true };
        actions.Controls.Add(cancel);
        actions.Controls.Add(save);
        layout.Controls.Add(actions);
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
                Preferences = _list.Items.Cast<ListViewItem>().Select(item => {
                    var p = (ProviderPreference)item.Tag!; p.Enabled = item.Checked; return p;
                }).ToList();
                if (savePreferences is null) ProviderSettings.Save(Preferences);
                else savePreferences(Preferences);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
            { MessageBox.Show(this, "No se pudo guardar la configuración. Comprueba los permisos de tu carpeta de usuario.", Text); }
        };
        _list.Items[0].Selected = true;
        SelectProvider();
    }

    private void StoreKey()
    {
        if (_edited && _editing is not null) _editing.SetKey(_key.Text);
        _edited = false;
    }

    private void SelectProvider()
    {
        if (_list.SelectedItems.Count == 0) return;
        StoreKey();
        _editing = (ProviderPreference)_list.SelectedItems[0].Tag!;
        var definition = Providers.All.Single(p => p.Id == _editing.Id);
        _help.Text = definition.Help;
        _loading = true;
        try { _key.Text = definition.NeedsKey ? _editing.ReadKey() : ""; }
        catch (Exception error) when (error is CryptographicException or FormatException)
        { _key.Text = ""; _help.Text += " La clave guardada no se puede leer; introdúcela otra vez."; }
        finally { _loading = false; }
        _key.Enabled = definition.NeedsKey;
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
        _test.Enabled = true;
        item.SubItems[1].Text = reading.Error ?? "Conectado";
        if (_editing?.Id == preference.Id) _status.Text = reading.Error ?? "Conexión correcta";
    }
}
