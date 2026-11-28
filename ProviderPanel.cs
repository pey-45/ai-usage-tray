namespace UsageTray;

internal sealed class ProviderPanel : Form
{
    private readonly ProviderScrollPanel _content = new() { Dock = DockStyle.Fill };
    private readonly LinkLabel _refresh = new() { Text = "Actualizar", AutoSize = true, Margin = new Padding(12, 10, 18, 12) };
    private readonly FlowLayoutPanel _footer = new() { Dock = DockStyle.Bottom, AutoSize = true };
    private readonly Font _headingFont;

    public ProviderPanel(ProviderState[] providers, Rectangle anchor, Func<Task> refresh, Action configure)
    {
        Text = "Uso de IA";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        _headingFont = new Font(Font, FontStyle.Bold);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(440, 480);
        var settings = new LinkLabel { Text = "Proveedores…", AutoSize = true, Margin = new Padding(0, 10, 12, 12) };
        _refresh.LinkClicked += async (_, _) => await refresh();
        settings.LinkClicked += (_, _) => configure();
        _footer.Controls.Add(_refresh);
        _footer.Controls.Add(settings);
        Controls.Add(_content);
        Controls.Add(_footer);
        UpdateReading(providers, false);
        Shown += (_, _) =>
        {
            var area = Screen.FromRectangle(anchor).WorkingArea;
            Height = Math.Min(Height, area.Height);
            Location = new Point(Math.Clamp(anchor.Right - Width, area.Left, Math.Max(area.Left, area.Right - Width)),
                Math.Clamp(anchor.Top - Height - 8, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        };
        Deactivate += (_, _) => Close();
    }

    public void UpdateReading(ProviderState[] providers, bool refreshing)
    {
        _refresh.Enabled = !refreshing;
        _refresh.Text = refreshing ? "Actualizando…" : "Actualizar";
        int scroll = _content.ScrollOffset;
        _content.Items.SuspendLayout();
        foreach (Control control in _content.Items.Controls.Cast<Control>().ToArray()) control.Dispose();
        bool dark = RegistryTheme();
        BackColor = dark ? Color.FromArgb(32, 32, 32) : Color.White;
        ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(28, 28, 28);
        foreach (var link in _footer.Controls.OfType<LinkLabel>()) link.LinkColor = dark ? Color.LightSkyBlue : Color.RoyalBlue;
        foreach (var provider in providers)
        {
            int width = _content.ContentWidth;
            var card = new FlowLayoutPanel { Width = width, AutoSize = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Margin = new Padding(0, 0, 0, 16) };
            card.Controls.Add(new Label { Text = provider.Definition.Name, Font = _headingFont,
                AutoSize = true, Margin = new Padding(0, 0, 0, 5) });
            if (provider.Reading.Error is { } error)
                card.Controls.Add(Label(error + (provider.UpdatedAt is { } old ? $" · último dato válido {old.ToLocalTime():HH:mm}" : ""), width, Color.DarkOrange));
            foreach (var metric in provider.Reading.Metrics)
            {
                card.Controls.Add(Label($"{metric.Label}: {metric.Text}", width, ForeColor));
                if (metric.Percent is { } percent)
                {
                    var bar = new MetricBar(percent, dark) { Width = width, Height = 6,
                        Margin = new Padding(0, 2, 0, 5), AccessibleName = metric.Label };
                    card.Controls.Add(bar);
                }
                if (metric.ResetAt is { } reset)
                    card.Controls.Add(Label("Reinicio: " + reset.ToLocalTime().ToString("ddd dd/MM HH:mm", System.Globalization.CultureInfo.GetCultureInfo("es-ES")), width, dark ? Color.Silver : Color.DimGray));
            }
            if (provider.UpdatedAt is { } updated)
                card.Controls.Add(Label($"Consultado a las {updated.ToLocalTime():HH:mm:ss}", width, dark ? Color.Silver : Color.DimGray));
            else if (provider.Reading.Error is null)
                card.Controls.Add(Label("Esperando la primera consulta…", width, ForeColor));
            _content.Items.Controls.Add(card);
        }
        _content.Items.ResumeLayout(true);
        _content.RefreshRange();
        _content.ScrollTo(scroll);
    }

    private static Label Label(string text, int width, Color color) => new() {
        Text = text, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = color,
        Margin = new Padding(0, 2, 0, 3)
    };

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _headingFont.Dispose();
    }

    private static bool RegistryTheme()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    private sealed class MetricBar(double percent, bool dark) : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(dark ? Color.FromArgb(64, 64, 64) : Color.FromArgb(225, 225, 225));
            using var brush = new SolidBrush(percent >= 90 ? Color.FromArgb(240, 90, 90)
                : percent >= 75 ? Color.FromArgb(239, 176, 39) : Color.FromArgb(93, 202, 90));
            e.Graphics.FillRectangle(brush, 0, 0, (int)(Width * Math.Clamp(percent, 0, 100) / 100), Height);
        }
    }
}
