namespace UsageTray;

internal sealed class ProviderPanel : Form
{
    private readonly ProviderScrollPanel _content = new() { Dock = DockStyle.Fill };
    private readonly LinkLabel _refresh = new() { Text = "Actualizar", AutoSize = true, Margin = new Padding(12, 10, 18, 12) };
    private readonly FlowLayoutPanel _footer = new() { Dock = DockStyle.Bottom, AutoSize = true };
    private readonly Font _headingFont;
    private readonly bool? _darkMode;
    private ProviderState[] _providers;
    private bool _refreshing;

    public ProviderPanel(ProviderState[] providers, Rectangle anchor, Func<Task> refresh, Action configure, bool? darkMode = null)
    {
        _darkMode = darkMode;
        _providers = providers;
        SuspendLayout();
        Text = "Uso de IA";
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        _headingFont = new Font(Font, FontStyle.Bold);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        var screen = Screen.FromRectangle(anchor);
        Location = screen.WorkingArea.Location;
        ClientSize = new Size(440, 480);
        var settings = new LinkLabel { Text = "Configuración…", AutoSize = true, Margin = new Padding(0, 10, 12, 12) };
        _refresh.LinkClicked += async (_, _) => await refresh();
        settings.LinkClicked += (_, _) => configure();
        _footer.Controls.Add(_refresh);
        _footer.Controls.Add(settings);
        Controls.Add(_content);
        Controls.Add(_footer);
        _content.SizeChanged += (_, _) => FitCards();
        _content.DpiChangedAfterParent += (_, _) => FitCards();
        Load += (_, _) =>
        {
            var area = screen.WorkingArea;
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            Location = new Point(Math.Clamp(anchor.Right - Width, area.Left, area.Right - Width),
                Math.Clamp(anchor.Top - Height - LogicalToDeviceUnits(8), area.Top, area.Bottom - Height));
            UpdateReading(_providers, _refreshing);
        };
        Deactivate += (_, _) => Close();
        ResumeLayout(false);
    }

    public void UpdateReading(ProviderState[] providers, bool refreshing)
    {
        _providers = providers;
        _refreshing = refreshing;
        _refresh.Enabled = !refreshing;
        _refresh.Text = refreshing ? "Actualizando…" : "Actualizar";
        int scroll = _content.ScrollOffset;
        _content.Items.SuspendLayout();
        foreach (Control control in _content.Items.Controls.Cast<Control>().ToArray()) control.Dispose();
        bool dark = _darkMode ?? RegistryTheme();
        BackColor = dark ? Color.FromArgb(32, 32, 32) : Color.White;
        ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(28, 28, 28);
        var secondary = dark ? Color.Silver : Color.DimGray;
        foreach (var link in _footer.Controls.OfType<LinkLabel>())
        {
            link.LinkColor = link.VisitedLinkColor = dark ? Color.LightSkyBlue : Color.RoyalBlue;
            link.ActiveLinkColor = dark ? Color.White : Color.DarkBlue;
            link.DisabledLinkColor = secondary;
        }
        int width = _content.ContentWidth;
        foreach (var provider in providers)
        {
            var card = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(16)) };
            card.Controls.Add(new Label { Text = provider.DisplayName, Font = _headingFont,
                AutoSize = true, MaximumSize = new Size(width, 0), Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(5)) });
            if (provider.Reading.Error is { } error)
                card.Controls.Add(Label(error + (provider.UpdatedAt is { } old ? $" · último dato válido {old.ToLocalTime():HH:mm}" : ""),
                    width, dark ? Color.Orange : Color.SaddleBrown));
            foreach (var metric in provider.Reading.Metrics)
            {
                card.Controls.Add(Label($"{metric.Label}: {metric.Text}", width, ForeColor));
                if (metric.Percent is { } percent)
                {
                    var bar = new MetricBar(percent, dark) { Width = width, Height = LogicalToDeviceUnits(6),
                        Margin = new Padding(0, LogicalToDeviceUnits(2), 0, LogicalToDeviceUnits(5)), AccessibleName = metric.Label };
                    card.Controls.Add(bar);
                }
                if (metric.ResetAt is { } reset)
                    card.Controls.Add(Label("Reinicio: " + reset.ToLocalTime().ToString("ddd dd/MM HH:mm", System.Globalization.CultureInfo.GetCultureInfo("es-ES")), width, secondary));
            }
            if (provider.UpdatedAt is { } updated)
                card.Controls.Add(Label($"Consultado a las {updated.ToLocalTime():HH:mm:ss}", width, secondary));
            else if (provider.Reading.Error is null)
                card.Controls.Add(Label("Esperando la primera consulta…", width, ForeColor));
            _content.Items.Controls.Add(card);
        }
        _content.Items.ResumeLayout(true);
        _content.RefreshRange();
        _content.ScrollTo(scroll);
    }

    private Label Label(string text, int width, Color color) => new() {
        Text = text, AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = color,
        Margin = new Padding(0, LogicalToDeviceUnits(2), 0, LogicalToDeviceUnits(3))
    };

    private void FitCards()
    {
        int width = _content.ContentWidth;
        _content.Items.SuspendLayout();
        foreach (Control card in _content.Items.Controls)
        {
            card.SuspendLayout();
            foreach (Control control in card.Controls)
            {
                if (control is Label) control.MaximumSize = new Size(width, 0);
                else control.Width = width;
            }
            card.ResumeLayout(true);
        }
        _content.Items.ResumeLayout(true);
        _content.RefreshRange();
    }

    protected override void WndProc(ref Message m)
    {
        const int settingChange = 0x001A;
        const int themeChanged = 0x031A;
        base.WndProc(ref m);
        if (m.Msg is settingChange or themeChanged && Visible && _darkMode is null
            && RegistryTheme() != (BackColor == Color.FromArgb(32, 32, 32)))
            UpdateReading(_providers, _refreshing);
    }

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
