using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

namespace UsageTray;

internal sealed class ProviderPanel : Form
{
    private const int WsExToolWindow = 0x80;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private static readonly CultureInfo EsCulture = CultureInfo.GetCultureInfo("es-ES");

    private readonly ProviderScrollPanel _content = new() { Dock = DockStyle.Fill };
    private readonly LinkLabel _refresh = new() { Text = "Actualizar", AutoSize = true, Margin = new Padding(14, 10, 18, 12) };
    private readonly FlowLayoutPanel _footer = new() { Dock = DockStyle.Bottom, AutoSize = true };
    private readonly Panel _footerDivider = new() { Dock = DockStyle.Bottom, Height = 1 };
    private readonly Font _providerFont;
    private readonly Font _valueFont;
    private readonly Font _labelFont;
    private readonly Font _metaFont;
    private readonly bool? _darkMode;
    private ProviderState[] _providers;
    private bool _refreshing;
    private Color _borderColor;

    public ProviderPanel(ProviderState[] providers, Rectangle anchor, Func<Task> refresh, Action configure, bool? darkMode = null)
    {
        _darkMode = darkMode;
        _providers = providers;
        SuspendLayout();
        Text = "";
        AccessibleName = "Panel de uso de IA";
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        _providerFont = new Font("Segoe UI", 11f, FontStyle.Bold);
        _valueFont = new Font("Segoe UI", 11f, FontStyle.Bold);
        _labelFont = new Font("Segoe UI", 9f, FontStyle.Regular);
        _metaFont = new Font("Segoe UI", 8.25f, FontStyle.Regular);
        FormBorderStyle = FormBorderStyle.None;
        Padding = new Padding(1);
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        StartPosition = FormStartPosition.Manual;
        var screen = Screen.FromRectangle(anchor);
        Location = screen.WorkingArea.Location;
        ClientSize = new Size(360, 440);
        _content.Items.Padding = new Padding(14, 14, 14, 6);
        var settings = new LinkLabel { Text = "Configuración…", AutoSize = true, Margin = new Padding(0, 10, 14, 12) };
        _refresh.LinkClicked += async (_, _) => await refresh();
        settings.LinkClicked += (_, _) => configure();
        _footer.Controls.Add(_refresh);
        _footer.Controls.Add(settings);
        Controls.Add(_content);
        Controls.Add(_footerDivider);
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
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        ResumeLayout(false);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExToolWindow;
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int preference = DwmwcpRound;
        _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_borderColor, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    internal static string FormatReset(DateTimeOffset resetAt, DateTimeOffset? now = null)
    {
        var target = resetAt.ToLocalTime();
        var today = (now ?? DateTimeOffset.Now).ToLocalTime().Date;
        if (target.Date == today)
            return $"Reinicio {target.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        if (target.Date == today.AddDays(1))
            return $"Reinicio mañana {target.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        string day = target.ToString("ddd", EsCulture).TrimEnd('.');
        return $"Reinicio {day} {target.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)}";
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
        ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(24, 24, 24);
        _borderColor = dark ? Color.FromArgb(64, 64, 64) : Color.FromArgb(210, 210, 210);
        var dividerColor = dark ? Color.FromArgb(52, 52, 52) : Color.FromArgb(232, 232, 232);
        var labelColor = dark ? Color.FromArgb(212, 212, 212) : Color.FromArgb(68, 68, 68);
        var secondary = dark ? Color.FromArgb(152, 152, 152) : Color.FromArgb(112, 112, 112);
        _footerDivider.BackColor = dividerColor;
        foreach (var link in _footer.Controls.OfType<LinkLabel>())
        {
            link.LinkColor = link.VisitedLinkColor = dark ? Color.LightSkyBlue : Color.RoyalBlue;
            link.ActiveLinkColor = dark ? Color.White : Color.DarkBlue;
            link.DisabledLinkColor = secondary;
        }

        int width = _content.ContentWidth;
        var now = DateTimeOffset.Now;
        for (int p = 0; p < providers.Length; p++)
        {
            var provider = providers[p];
            if (p > 0)
            {
                _content.Items.Controls.Add(new Panel
                {
                    BackColor = dividerColor,
                    Width = width,
                    Height = 1,
                    Margin = new Padding(0, LogicalToDeviceUnits(2), 0, LogicalToDeviceUnits(14))
                });
            }

            var card = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(8))
            };
            card.Controls.Add(new Label
            {
                Text = provider.DisplayName,
                Font = _providerFont,
                ForeColor = ForeColor,
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(10))
            });

            bool showError = provider.Reading.Error is not null && provider.Reading.RetryAt is null;
            if (showError)
            {
                card.Controls.Add(new Label
                {
                    Text = provider.Reading.Error,
                    Font = _labelFont,
                    ForeColor = dark ? Color.Orange : Color.SaddleBrown,
                    AutoSize = true,
                    MaximumSize = new Size(width, 0),
                    Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(8))
                });
            }

            for (int i = 0; i < provider.Reading.Metrics.Count; i++)
            {
                var metric = provider.Reading.Metrics[i];
                bool isLast = i == provider.Reading.Metrics.Count - 1;
                int blockGap = isLast ? LogicalToDeviceUnits(4) : LogicalToDeviceUnits(12);

                var row = new TableLayoutPanel
                {
                    ColumnCount = 2,
                    RowCount = 1,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Width = width,
                    MinimumSize = new Size(width, 0),
                    MaximumSize = new Size(width, 0),
                    Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(metric.Percent is not null ? 4 : 2))
                };
                row.ColumnStyles.Add(new(SizeType.Percent, 100));
                row.ColumnStyles.Add(new(SizeType.AutoSize));
                row.Controls.Add(new Label
                {
                    Text = metric.Label,
                    Font = _labelFont,
                    ForeColor = labelColor,
                    AutoSize = true,
                    Anchor = AnchorStyles.Left | AnchorStyles.Bottom,
                    Margin = new Padding(0, 0, LogicalToDeviceUnits(8), LogicalToDeviceUnits(1))
                }, 0, 0);
                row.Controls.Add(new Label
                {
                    Text = metric.Text,
                    Font = _valueFont,
                    ForeColor = metric.Percent is { } pct ? ValueColor(pct, dark) : ForeColor,
                    AutoSize = true,
                    Anchor = AnchorStyles.Right | AnchorStyles.Bottom,
                    Margin = Padding.Empty
                }, 1, 0);
                card.Controls.Add(row);

                if (metric.Percent is { } percent)
                {
                    var bar = new MetricBar(percent, dark)
                    {
                        Width = width,
                        Height = LogicalToDeviceUnits(6),
                        Margin = new Padding(0, 0, 0, metric.ResetAt is not null ? LogicalToDeviceUnits(4) : blockGap),
                        AccessibleName = metric.Label
                    };
                    card.Controls.Add(bar);
                }

                if (metric.ResetAt is { } reset)
                {
                    card.Controls.Add(new Label
                    {
                        Text = FormatReset(reset, now),
                        Font = _metaFont,
                        ForeColor = secondary,
                        AutoSize = true,
                        MaximumSize = new Size(width, 0),
                        Margin = new Padding(0, 0, 0, blockGap)
                    });
                }
            }

            if (provider.Reading.Metrics.Count == 0 && !showError)
            {
                card.Controls.Add(new Label
                {
                    Text = "Esperando la primera consulta…",
                    Font = _labelFont,
                    ForeColor = secondary,
                    AutoSize = true,
                    MaximumSize = new Size(width, 0),
                    Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(6))
                });
            }

            _content.Items.Controls.Add(card);
        }

        _content.Items.ResumeLayout(true);
        _content.RefreshRange();
        _content.ScrollTo(scroll);
        Invalidate();
    }

    private static Color ValueColor(double percent, bool dark) => percent switch
    {
        >= 90 => dark ? Color.LightCoral : Color.Firebrick,
        >= 75 => dark ? Color.Gold : Color.SaddleBrown,
        _ => dark ? Color.WhiteSmoke : Color.FromArgb(24, 24, 24)
    };

    private void FitCards()
    {
        int width = _content.ContentWidth;
        _content.Items.SuspendLayout();
        foreach (Control item in _content.Items.Controls)
        {
            if (item is FlowLayoutPanel card)
            {
                card.SuspendLayout();
                foreach (Control control in card.Controls)
                {
                    if (control is Label) control.MaximumSize = new Size(width, 0);
                    else if (control is TableLayoutPanel row)
                    {
                        row.MinimumSize = new Size(width, 0);
                        row.MaximumSize = new Size(width, 0);
                        row.Width = width;
                    }
                    else control.Width = width;
                }
                card.ResumeLayout(true);
            }
            else
            {
                item.Width = width;
            }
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
        if (disposing)
        {
            _providerFont.Dispose();
            _valueFont.Dispose();
            _labelFont.Dispose();
            _metaFont.Dispose();
        }
    }

    private static bool RegistryTheme()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private sealed class MetricBar(double percent, bool dark) : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int radius = Height;
            using var trackBrush = new SolidBrush(dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(228, 228, 228));
            FillPill(e.Graphics, trackBrush, 0, 0, Width, Height, radius);

            int fillWidth = (int)Math.Round(Width * Math.Clamp(percent, 0, 100) / 100.0);
            if (fillWidth <= 0) return;
            using var fillBrush = new SolidBrush(percent >= 90 ? Color.FromArgb(240, 90, 90)
                : percent >= 75 ? Color.FromArgb(239, 176, 39) : Color.FromArgb(93, 202, 90));
            FillPill(e.Graphics, fillBrush, 0, 0, Math.Max(fillWidth, Height), Height, radius);
        }

        private static void FillPill(Graphics g, Brush brush, int x, int y, int width, int height, int diameter)
        {
            if (width <= 0 || height <= 0) return;
            int d = Math.Min(diameter, Math.Min(width, height));
            using var path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
            path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(brush, path);
        }
    }
}
