using System.Runtime.InteropServices;

namespace UsageTray;

internal sealed class UsageAlertForm : Form
{
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private readonly Rectangle _anchor;
    private readonly Action? _open;
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly int _autoCloseSeconds;
    private readonly bool _pauseOnHover;
    private readonly Font _bodyFont = new("Segoe UI", 9f);
    private readonly Font _titleFont = new("Segoe UI", 10.5f, FontStyle.Bold);
    private readonly Font _providerFont = new("Segoe UI", 9f, FontStyle.Bold);
    private readonly Font _hintFont = new("Segoe UI", 8.25f, FontStyle.Regular);
    private readonly Font _closeFont = new("Segoe UI", 9f, FontStyle.Bold);
    private readonly Label _hint = new() { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
    private readonly Label _close = new()
    {
        Text = "✕",
        AutoSize = false,
        Size = new Size(22, 22),
        TextAlign = ContentAlignment.MiddleCenter,
        Cursor = Cursors.Hand,
        AccessibleName = "Cerrar aviso"
    };
    private Color _borderColor;
    private bool _opened;
    private int _hoverDepth;

    public UsageAlertForm(IReadOnlyList<UsageAlertNotice> notices, Rectangle anchor, bool dark, Action? open,
        int autoCloseSeconds = 30, bool pauseOnHover = true)
    {
        _anchor = anchor;
        _open = open;
        _autoCloseSeconds = Math.Clamp(autoCloseSeconds, 0, 86_400);
        _pauseOnHover = pauseOnHover && _autoCloseSeconds > 0;
        _timer.Interval = _autoCloseSeconds > 0 ? _autoCloseSeconds * 1000 : 30_000;
        SuspendLayout();
        Text = "";
        AccessibleName = "Aviso de límite de uso";
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = _bodyFont;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Padding = new Padding(1);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Width = 340,
            Padding = new Padding(14, 10, 10, 10)
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));

        var header = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Margin = new Padding(0, 0, 0, 8)
        };
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.Controls.Add(new Label
        {
            Text = "Cerca del límite",
            Font = _titleFont,
            AutoSize = true,
            Anchor = AnchorStyles.Left
        }, 0, 0);
        _close.Font = _closeFont;
        _close.Margin = new Padding(8, 0, 0, 0);
        header.Controls.Add(_close, 1, 0);
        layout.Controls.Add(header);

        foreach (var notice in notices)
        {
            layout.Controls.Add(new Label
            {
                Text = notice.ProviderName,
                Font = _providerFont,
                AutoSize = true,
                MaximumSize = new Size(304, 0),
                Margin = new Padding(0, 0, 0, 3)
            });
            foreach (var detail in notice.Details)
                layout.Controls.Add(new Label
                {
                    Text = detail,
                    AutoSize = true,
                    MaximumSize = new Size(304, 0),
                    Margin = new Padding(0, 0, 0, 3)
                });
        }
        _hint.Text = _open is null ? "Vista previa del aviso" : "Haz clic para abrir el panel de uso";
        _hint.Font = _hintFont;
        layout.Controls.Add(_hint);
        Controls.Add(layout);
        ApplyTheme(dark);

        _timer.Tick += (_, _) => Close();
        _close.Click += (_, _) => Close();
        if (_open is not null)
        {
            Click += (_, _) => OpenDetail();
            foreach (var control in Descendants(layout))
                if (control != _close)
                    control.Click += (_, _) => OpenDetail();
        }
        if (_pauseOnHover)
        {
            MouseEnter += (_, _) => EnterHover();
            MouseLeave += (_, _) => LeaveHover();
            foreach (var control in Descendants(layout))
            {
                control.MouseEnter += (_, _) => EnterHover();
                control.MouseLeave += (_, _) => LeaveHover();
            }
        }
        ResumeLayout(false);
    }

    internal static bool IsDarkTaskbarTheme()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return (key?.GetValue("SystemUsesLightTheme") ?? key?.GetValue("AppsUseLightTheme")) is 0;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExToolWindow | WsExNoActivate;
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int preference = DwmwcpRound;
        _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var screen = _anchor.IsEmpty ? Screen.PrimaryScreen : Screen.FromRectangle(_anchor);
        var area = (screen ?? Screen.PrimaryScreen!).WorkingArea;
        int margin = LogicalToDeviceUnits(8);
        int width = Math.Min(Width, area.Width);
        int height = Math.Min(Height, area.Height);
        int x = _anchor.IsEmpty
            ? area.Right - width - margin
            : _anchor.Left + (_anchor.Width - width) / 2;
        int y = _anchor.IsEmpty ? area.Bottom - height - margin : _anchor.Top - height - margin;
        Location = new Point(
            Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height)));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_autoCloseSeconds > 0) _timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_borderColor, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _bodyFont.Dispose();
            _titleFont.Dispose();
            _providerFont.Dispose();
            _hintFont.Dispose();
            _closeFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ApplyTheme(bool dark)
    {
        BackColor = dark ? Color.FromArgb(32, 32, 32) : Color.White;
        ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(24, 24, 24);
        _borderColor = dark ? Color.FromArgb(64, 64, 64) : Color.FromArgb(210, 210, 210);
        _hint.ForeColor = dark ? Color.FromArgb(152, 152, 152) : Color.FromArgb(112, 112, 112);
        _close.ForeColor = dark ? Color.FromArgb(180, 180, 180) : Color.FromArgb(100, 100, 100);
        _close.MouseEnter += (_, _) => _close.ForeColor = dark ? Color.White : Color.Black;
        _close.MouseLeave += (_, _) => _close.ForeColor = dark ? Color.FromArgb(180, 180, 180) : Color.FromArgb(100, 100, 100);
    }

    private void EnterHover()
    {
        _hoverDepth++;
        _timer.Stop();
    }

    private void LeaveHover()
    {
        _hoverDepth = Math.Max(0, _hoverDepth - 1);
        if (_hoverDepth == 0 && _autoCloseSeconds > 0 && !_opened) _timer.Start();
    }

    private void OpenDetail()
    {
        if (_opened || _open is null) return;
        _opened = true;
        Close();
        _open();
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(control => new[] { control }.Concat(Descendants(control)));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
