using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static UsageTray.NativeMethods;

namespace UsageTray;

internal sealed class ProviderPanel : Form
{
    private const int WsExToolWindow = 0x80;
    // Duraciones parecidas a los flyouts de Wi-Fi/volumen de Windows 11.
    private const int OpenMilliseconds = 250, CloseMilliseconds = 160;
    internal static bool AnimationsEnabled = true;
    private const int DwmUseImmersiveDarkMode = 20, DwmCornerPreference = 33, DwmBorderColor = 34;
    private const uint SwpNoZOrder = 0x0004, SwpShowWindow = 0x0040;
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl
        | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    private readonly Func<Task> _refresh;
    private readonly Action _configure;
    private readonly List<LayoutItem> _items = [];
    private readonly Dictionary<Color, SolidBrush> _brushes = [];
    private ProviderContent[] _providers = [];
    private Font _emphasis = null!, _label = null!, _meta = null!;
    private bool? _darkMode;
    private bool _dark, _refreshing, _positioning, _nativeBorder, _dismissing;
    private bool _layoutDirty = true;
    private Rectangle? _anchor;
    private DateTime _layoutDate;
    private (Point Position, long Time)? _deactivation;
    private int _dpi, _layoutWidth, _contentHeight, _offset, _wheelRemainder;
    private int? _dragOrigin;
    private int _dragOffset;
    private FooterAction _hover, _pressed, _keyboardAction;
    // Resaltado del pie con fundido corto, como los iconos de la barra de tareas (0 = sin resaltar, 1 = resaltado).
    private const int HoverInMilliseconds = 100, HoverOutMilliseconds = 200;
    private readonly double[] _hoverLevel = new double[3];
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 10 };
    private readonly System.Diagnostics.Stopwatch _hoverClock = new();
    private Color _background, _foreground, _secondary, _divider, _border, _track, _link, _error, _amber, _red;

    public ProviderPanel(Func<Task> refresh, Action configure, bool? darkMode = null)
    {
        _refresh = refresh;
        _configure = configure;
        _darkMode = darkMode;
        AccessibleName = Texts.PanelAccessibleName;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        _hoverTimer.Tick += (_, _) => StepHover();
        _ = Handle;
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

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        _ = DwmSetWindowAttribute(Handle, DwmCornerPreference, ref round, sizeof(int));
        ApplyTheme();
    }

    public void SetTheme(bool? darkMode)
    {
        _darkMode = darkMode;
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        using var theme = _darkMode is null
            ? Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize") : null;
        _dark = _darkMode ?? (theme?.GetValue("AppsUseLightTheme") is 0);
        _background = _dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(249, 249, 249);
        _foreground = _dark ? Color.WhiteSmoke : Color.FromArgb(28, 28, 28);
        _secondary = _dark ? Color.FromArgb(174, 174, 174) : Color.FromArgb(100, 100, 100);
        _divider = _dark ? Color.FromArgb(65, 65, 65) : Color.FromArgb(224, 224, 224);
        _track = _dark ? Color.FromArgb(76, 76, 76) : Color.FromArgb(224, 224, 224);
        _border = _dark ? Color.FromArgb(83, 83, 83) : SystemColors.ControlDark;
        _link = _dark ? Color.LightSkyBlue : Color.FromArgb(0, 80, 153);
        _error = _dark ? Color.Orange : Color.SaddleBrown;
        _amber = _dark ? Color.Gold : Color.SaddleBrown;
        _red = _dark ? Color.LightCoral : Color.Firebrick;
        int dark = _dark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
        int systemBorder = -1; // DWMWA_COLOR_DEFAULT
        _nativeBorder = DwmSetWindowAttribute(Handle, DwmBorderColor, ref systemBorder, sizeof(int)) == 0;
        Invalidate();
    }

    public void Prepare(Rectangle anchor)
    {
        _anchor = anchor;
        PositionPanel();
    }

    public void OpenAt(Rectangle anchor)
    {
        _deactivation = null;
        if (Visible)
        {
            SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            SetForegroundWindow(Handle);
            Activate();
            return;
        }

        Prepare(anchor);
        var final = Bounds;
        nint taskbar = AnimationsEnabled && SystemAnimations() ? TaskbarFor(final) : 0;
        if (taskbar != 0)
        {
            // Empieza escondido detrás de la barra de tareas, justo debajo de ella en el orden Z,
            // para que la barra tape la parte que aún no ha salido, como el flyout de volumen.
            int hiddenTop = Math.Max(final.Top, Screen.FromRectangle(final).WorkingArea.Bottom);
            SetWindowPos(Handle, taskbar, final.Left, hiddenTop, 0, 0, SwpNoSize | SwpNoActivate | SwpShowWindow);
        }
        else
            SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        // Sincroniza Visible si SetWindowPos no envió WM_SHOWWINDOW a WinForms.
        if (!Visible) Visible = true;
        Update();
        if (taskbar != 0)
        {
            // Activar sube la ventana por encima de la barra, así que se activa al terminar de salir.
            Slide(Top, final.Top, OpenMilliseconds, t => 1 - Math.Pow(1 - t, 4), taskbar);
            SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        SetForegroundWindow(Handle);
        Activate();
    }

    // Oculta deslizando hacia la barra de tareas; Dismiss() oculta al instante.
    internal void DismissAnimated()
    {
        if (!Visible || _dismissing) return;
        var final = Bounds;
        nint taskbar = AnimationsEnabled && SystemAnimations() ? TaskbarFor(final) : 0;
        if (taskbar != 0)
        {
            _dismissing = true;
            try
            {
                int hiddenTop = Math.Max(final.Top, Screen.FromRectangle(final).WorkingArea.Bottom);
                Slide(final.Top, hiddenTop, CloseMilliseconds, t => t * t * t, taskbar);
            }
            finally { _dismissing = false; }
        }
        Dismiss();
        if (taskbar != 0) SetWindowPos(Handle, 0, final.Left, final.Top, 0, 0, SwpNoSize | SwpNoActivate | SwpNoZOrder);
    }

    internal static bool SystemAnimations()
    {
        const uint getClientAreaAnimation = 0x1042;
        bool enabled = true;
        return !SystemParametersInfo(getClientAreaAnimation, 0, ref enabled, 0) || enabled;
    }

    // Movimiento sincronizado con el compositor: un paso por fotograma de pantalla (DwmFlush),
    // sin depender de la resolución de los temporizadores de WinForms. Dura un cuarto de segundo,
    // así que bloquear el hilo de la interfaz mientras tanto no se nota.
    private void Slide(int from, int to, int milliseconds, Func<double, double> ease, nint taskbar)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / milliseconds);
            int top = from + (int)Math.Round((to - from) * ease(t));
            // En cada paso se recoloca justo debajo de la barra: si algo la reordena (WinForms con TopMost,
            // el propio Explorer al activar la barra), el panel no llega a cruzarla por delante.
            SetWindowPos(Handle, taskbar, Left, top, 0, 0, SwpNoSize | SwpNoActivate);
            // Windows no pinta la parte que estaba fuera de la pantalla: se pinta según va asomando.
            Update();
            if (t >= 1) break;
            if (DwmFlush() != 0) Thread.Sleep(8);
        }
    }

    private static nint TaskbarFor(Rectangle bounds)
    {
        const uint nearest = 2;
        var monitor = MonitorFromPoint(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2), nearest);
        foreach (var name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            nint window = 0;
            while ((window = FindWindowEx(0, window, name, null)) != 0)
                if (MonitorFromWindow(window, nearest) == monitor && IsWindowVisible(window)) return window;
        }
        return 0;
    }

    private void PositionPanel()
    {
        if (_positioning || _anchor is not { } anchor) return;
        _positioning = true;
        try
        {
            var screen = anchor.Size.IsEmpty ? Screen.FromPoint(anchor.Location) : Screen.FromRectangle(anchor);
            var area = screen.WorkingArea;
            // Windows asigna el DPI del monitor al HWND antes de medir el panel oculto.
            if (!Visible && Screen.FromHandle(Handle).DeviceName != screen.DeviceName)
                SetWindowPos(Handle, 0, area.Left, area.Top, 1, 1, SwpNoActivate | SwpNoZOrder);

            int dpi = (int)GetDpiForWindow(Handle);
            if (dpi == 0) dpi = DeviceDpi;
            int width = Math.Min(Scale(360, dpi), area.Width);
            BuildLayout(width, dpi, DateTimeOffset.Now);
            int height = Math.Min(_contentHeight + Px(48) + 2, Math.Min(Px(440), area.Height));
            int left = Math.Clamp(anchor.Right - width, area.Left, area.Right - width);
            int top = Math.Clamp(anchor.Top - height - Px(8), area.Top, area.Bottom - height);
            if (Bounds != new Rectangle(left, top, width, height))
                SetWindowPos(Handle, 0, left, top, width, height, SwpNoActivate | SwpNoZOrder);
            ScrollTo(_offset);
        }
        finally { _positioning = false; }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // PositionPanel aplica el tamaño calculado para el contenido y el anclaje.
        e.Cancel = _anchor is not null;
        base.OnDpiChanged(e);
        PositionPanel();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        if (Visible && !_dismissing)
        {
            var position = Cursor.Position;
            DismissAnimated();
            _deactivation = (position, Environment.TickCount64);
        }
        base.OnDeactivate(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true;
        Dismiss();
    }

    internal void Dismiss()
    {
        _deactivation = null;
        _dismissing = true;
        try { Hide(); }
        finally { _dismissing = false; }
    }

    internal bool ConsumeDeactivationClick(Point position)
    {
        // El clic puede llegar después de que Windows active la barra de tareas.
        var deactivation = _deactivation;
        _deactivation = null;
        var tolerance = SystemInformation.DoubleClickSize;
        return deactivation is { } previous && Environment.TickCount64 - previous.Time <= SystemInformation.DoubleClickTime
            && Math.Abs(position.X - previous.Position.X) <= tolerance.Width
            && Math.Abs(position.Y - previous.Position.Y) <= tolerance.Height;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible)
        {
            Capture = false;
            _hover = _pressed = _keyboardAction = FooterAction.None;
            _hoverTimer.Stop();
            Array.Clear(_hoverLevel);
            _wheelRemainder = 0;
            Cursor = Cursors.Default;
        }
        base.OnVisibleChanged(e);
    }

    // Tras cambiar el idioma hay que recomponer el texto ya preparado, aunque los datos no cambien.
    public void Relocalize()
    {
        AccessibleName = Texts.PanelAccessibleName;
        _layoutDirty = true;
        PositionPanel();
        Invalidate();
    }

    public void UpdateReading(ProviderState[] providers, bool refreshing)
    {
        var content = providers.Select(p => new ProviderContent(p.DisplayName,
            p.Reading.RetryAt is null ? p.Reading.Error : null, p.Reading.Metrics)).ToArray();
        if (content.Length != _providers.Length || content.Where((p, i) => p.Name != _providers[i].Name
            || p.Error != _providers[i].Error || !p.Metrics.SequenceEqual(_providers[i].Metrics)).Any())
        {
            _providers = content;
            _layoutDirty = true;
        }
        if (_refreshing != refreshing)
        {
            _refreshing = refreshing;
            Invalidate(Footer);
        }
        PositionPanel();
    }

    private static int Scale(int value, int dpi) => (int)Math.Round(value * dpi / 96d);
    private int Px(int value) => Scale(value, _dpi);

    private void BuildLayout(int width, int dpi, DateTimeOffset now)
    {
        var date = now.ToLocalTime().Date;
        if (!_layoutDirty && _layoutWidth == width && _dpi == dpi && _layoutDate == date) return;
        if (_dpi != dpi)
        {
            if (_dpi != 0)
            {
                _offset = (int)Math.Round(_offset * (double)dpi / _dpi);
                DisposeFonts();
            }
            _dpi = dpi;
            _emphasis = new Font("Segoe UI Semibold", 15f * dpi / 96, FontStyle.Regular, GraphicsUnit.Pixel);
            _label = new Font("Segoe UI", 13f * dpi / 96, FontStyle.Regular, GraphicsUnit.Pixel);
            _meta = new Font("Segoe UI", 12f * dpi / 96, FontStyle.Regular, GraphicsUnit.Pixel);
        }
        _layoutDirty = false;
        _layoutWidth = width;
        _layoutDate = date;
        _items.Clear();
        int left = Px(16);
        int lineWidth = Math.Max(1, width - left - Px(18));
        int y = Px(14);
        foreach (var provider in _providers)
        {
            if (_items.Count != 0)
            {
                y += Px(10);
                _items.Add(new(null, new Rectangle(left, y, lineWidth, 1)));
                y += Px(12);
            }

            AddText(provider.Name, TextStyle.Heading, Px(8));
            if (provider.Error is { } error) AddText(error.Message, TextStyle.Error, Px(8));
            for (int i = 0; i < provider.Metrics.Count; i++)
            {
                var metric = provider.Metrics[i];
                int gap = i + 1 == provider.Metrics.Count ? Px(4) : Px(11);
                int maxValueWidth = Math.Max(1, lineWidth * 3 / 5);
                int valueWidth = Math.Clamp(TextRenderer.MeasureText(metric.Text, _emphasis, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width, 1, maxValueWidth);
                var valueStyle = ValueStyle(metric.Percent);
                int labelWidth = Math.Max(1, lineWidth - valueWidth - Px(8));
                int labelHeight = Measure(metric.Label, _label, labelWidth);
                int valueHeight = Measure(metric.Text, _emphasis, valueWidth);
                int rowHeight = Math.Max(labelHeight, valueHeight);
                _items.Add(new(metric.Label, new Rectangle(left, y + rowHeight - labelHeight, labelWidth, labelHeight), TextStyle.Label));
                _items.Add(new(metric.Text, new Rectangle(left + lineWidth - valueWidth, y + rowHeight - valueHeight,
                    valueWidth, valueHeight), valueStyle));
                y += rowHeight;

                if (metric.Percent is { } percent)
                {
                    y += Px(4);
                    _items.Add(new(null, new Rectangle(left, y, lineWidth, Px(6)), Percent: percent));
                    y += Px(6);
                }

                if (metric.ResetAt is { } reset)
                {
                    y += Px(3);
                    AddText(Texts.FormatReset(reset, now), TextStyle.Secondary, 0);
                }
                y += gap;
            }
            if (provider.Metrics.Count == 0 && provider.Error is null)
                AddText(Texts.WaitingFirstQuery, TextStyle.Secondary, Px(4));
        }
        _contentHeight = y + Px(10);
        AccessibleDescription = string.Join(Environment.NewLine, _items.Where(item => item.Text is not null).Select(item => item.Text));
        Invalidate();

        void AddText(string text, TextStyle style, int gap)
        {
            int height = Measure(text, TextFont(style), lineWidth);
            _items.Add(new(text, new Rectangle(left, y, lineWidth, height), style));
            y += height + gap;
        }
    }

    private static int Measure(string text, Font font, int width) =>
        TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), Wrap).Height;

    private enum TextStyle { Label, Heading, Value, Secondary, Error, Amber, Red }
    private enum FooterAction { None, Refresh, Configure }
    // Umbrales de aviso del porcentaje (inclusivos).
    private const int WarningPercent = 75, CriticalPercent = 90;
    private readonly record struct ProviderContent(string Name, ProviderError? Error, IReadOnlyList<UsageMetric> Metrics);
    private readonly record struct LayoutItem(string? Text, Rectangle Bounds, TextStyle Style = TextStyle.Label, double? Percent = null);

    private Font TextFont(TextStyle style) => style switch
    {
        TextStyle.Heading or TextStyle.Value or TextStyle.Amber or TextStyle.Red => _emphasis,
        TextStyle.Secondary => _meta,
        _ => _label
    };

    private Color TextColor(TextStyle style) => style switch
    {
        TextStyle.Secondary => _secondary,
        TextStyle.Error => _error,
        TextStyle.Amber => _amber,
        TextStyle.Red => _red,
        _ => _foreground
    };

    private static TextStyle ValueStyle(double? percent) => percent switch
    {
        >= CriticalPercent => TextStyle.Red,
        >= WarningPercent => TextStyle.Amber,
        _ => TextStyle.Value
    };

    private static Color BarColor(double percent) => percent switch
    {
        >= CriticalPercent => Color.FromArgb(240, 90, 90),
        >= WarningPercent => Color.FromArgb(239, 176, 39),
        _ => Color.FromArgb(93, 202, 90)
    };

    private SolidBrush BrushFor(Color color)
    {
        if (!_brushes.TryGetValue(color, out var brush)) _brushes[color] = brush = new SolidBrush(color);
        return brush;
    }

    private Rectangle Viewport => new(1, 1, Math.Max(0, ClientSize.Width - 2), Math.Max(0, ClientSize.Height - Px(48) - 2));
    private Rectangle Footer => new(1, Viewport.Bottom, Viewport.Width, Math.Max(0, ClientSize.Height - Viewport.Bottom - 1));
    private int MaximumScroll => Math.Max(0, _contentHeight - Viewport.Height);
    internal int ScrollOffset => _offset;
    internal int ScrollLineHeight => _label.Height;
    internal int ScrollPageHeight => Viewport.Height;

    private Rectangle Thumb
    {
        get
        {
            var viewport = Viewport;
            int height = Math.Min(viewport.Height, Math.Max(Px(24),
                (int)((double)viewport.Height * viewport.Height / Math.Max(1, _contentHeight))));
            int top = MaximumScroll == 0 ? 0 : (int)((double)_offset / MaximumScroll * (viewport.Height - height));
            return new Rectangle(viewport.Right - Px(9), viewport.Top + top, Px(5), height);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.FillRectangle(BrushFor(_background), e.ClipRectangle);
        if (_dpi == 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var clip = g.Save();
        g.IntersectClip(Viewport);
        foreach (var item in _items)
        {
            var bounds = item.Bounds;
            bounds.Offset(0, Viewport.Top - _offset);
            if (!Viewport.IntersectsWith(bounds)) continue;
            if (item.Text is { } text)
            {
                var align = item.Style is TextStyle.Value or TextStyle.Amber or TextStyle.Red
                    ? TextFormatFlags.Right : TextFormatFlags.Left;
                TextRenderer.DrawText(g, text, TextFont(item.Style), bounds, TextColor(item.Style),
                    Wrap | align | TextFormatFlags.PreserveGraphicsClipping);
            }
            else if (item.Percent is { } percent)
            {
                FillPill(g, _track, bounds);
                int fill = (int)Math.Round(bounds.Width * Math.Clamp(percent, 0, 100) / 100);
                if (fill > 0)
                    FillPill(g, BarColor(percent), bounds with { Width = fill });
            }
            else
                g.FillRectangle(BrushFor(_divider), bounds);
        }
        if (MaximumScroll > 0)
            FillPill(g, _dragOrigin is not null ? _secondary : Color.Gray, Thumb);
        g.Restore(clip);

        g.FillRectangle(BrushFor(_divider), Footer.X, Footer.Y, Footer.Width, 1);
        DrawAction(FooterAction.Refresh, _refreshing ? Texts.Refreshing : Texts.Refresh);
        DrawAction(FooterAction.Configure, Texts.PanelSettings);
        if (!_nativeBorder)
            ControlPaint.DrawBorder(g, ClientRectangle, _border, ButtonBorderStyle.Solid);

        void DrawAction(FooterAction action, string text)
        {
            var bounds = ActionBounds(action);
            bool enabled = IsEnabled(action);
            double level = enabled ? _hoverLevel[(int)action] : 0;
            bool pressed = enabled && _pressed == action && _hover == action;
            if (pressed || level > 0)
            {
                // Pulsado se ve al instante; el resaltado normal aparece y desaparece con fundido.
                var shade = _dark ? (pressed ? 75 : 57) : (pressed ? 221 : 235);
                var target = Color.FromArgb(shade, shade, shade);
                double amount = pressed ? 1 : level;
                FillRounded(g, Color.FromArgb(Mix(_background.R, target.R, amount), Mix(_background.G, target.G, amount),
                    Mix(_background.B, target.B, amount)), bounds, Px(4));
            }
            TextRenderer.DrawText(g, text, _label, bounds, enabled ? _link : _secondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (enabled && _keyboardAction == action) ControlPaint.DrawFocusRectangle(g, bounds, _link, _background);
        }
    }

    private static int Mix(int from, int to, double amount) => (int)Math.Round(from + (to - from) * amount);

    // Lanza el fundido hacia el estado de resaltado actual.
    private void AnimateHover()
    {
        if (!AnimationsEnabled || !SystemAnimations())
        {
            for (int i = 0; i < _hoverLevel.Length; i++) _hoverLevel[i] = HoverTarget((FooterAction)i);
            Invalidate(Footer);
            return;
        }
        if (!_hoverTimer.Enabled) { _hoverClock.Restart(); _hoverTimer.Start(); }
        Invalidate(Footer);
    }

    private bool IsEnabled(FooterAction action) => action != FooterAction.Refresh || !_refreshing;

    private double HoverTarget(FooterAction action) => action != FooterAction.None
        && (_hover == action || _pressed == action) && IsEnabled(action) ? 1 : 0;

    private void StepHover()
    {
        double elapsed = _hoverClock.Elapsed.TotalMilliseconds;
        _hoverClock.Restart();
        bool moving = false;
        for (int i = 1; i < _hoverLevel.Length; i++)
        {
            double target = HoverTarget((FooterAction)i), level = _hoverLevel[i];
            if (level == target) continue;
            double step = elapsed / (target > level ? HoverInMilliseconds : HoverOutMilliseconds);
            _hoverLevel[i] = target > level ? Math.Min(target, level + step) : Math.Max(target, level - step);
            moving |= _hoverLevel[i] != target;
        }
        if (!moving) _hoverTimer.Stop();
        Invalidate(Footer);
    }

    // Redondeado del pie: resta un píxel en los bordes derecho e inferior.
    private void FillRounded(Graphics g, Color color, Rectangle bounds, int radius) =>
        FillShape(g, color, bounds, radius * 2, 1);

    // Píldora de las barras y del desplazador: el alto hace de diámetro y no resta bordes.
    private void FillPill(Graphics g, Color color, Rectangle bounds) =>
        FillShape(g, color, bounds, bounds.Height, 0);

    private void FillShape(Graphics g, Color color, Rectangle bounds, int diameter, int inset)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        int d = Math.Min(diameter, Math.Min(bounds.Width, bounds.Height));
        using var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d - inset, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d - inset, bounds.Bottom - d - inset, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d - inset, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(BrushFor(color), path);
    }

    private Rectangle ActionBounds(FooterAction action)
    {
        int width = Math.Max(0, (Footer.Width - Px(36)) / 2);
        int left = Footer.Left + Px(14) + (action == FooterAction.Configure ? width + Px(8) : 0);
        return new Rectangle(left, Footer.Top + Px(6), width, Math.Max(0, Footer.Height - Px(12)));
    }

    private FooterAction HitAction(Point point) => ActionBounds(FooterAction.Configure).Contains(point)
        ? FooterAction.Configure : IsEnabled(FooterAction.Refresh) && ActionBounds(FooterAction.Refresh).Contains(point)
        ? FooterAction.Refresh : FooterAction.None;

    internal void ScrollWheel(int delta, int lines)
    {
        if (lines == 0 || MaximumScroll == 0) return;
        const int wheelDelta = 120;
        int accumulated = _wheelRemainder + delta;
        int steps = accumulated / wheelDelta;
        _wheelRemainder = accumulated % wheelDelta;
        ScrollTo(_offset - steps * (lines < 0 ? ScrollPageHeight : lines * ScrollLineHeight));
    }

    internal void ScrollTo(int offset)
    {
        int next = Math.Clamp(offset, 0, MaximumScroll);
        if (next == _offset) return;
        _offset = next;
        Invalidate(Viewport);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (ClientRectangle.Contains(e.Location)) ScrollWheel(e.Delta, SystemInformation.MouseWheelScrollLines);
        base.OnMouseWheel(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _keyboardAction = FooterAction.None;
        _pressed = _hover = HitAction(e.Location);
        if (MaximumScroll > 0 && Viewport.Contains(e.Location) && e.X >= Width - Px(14))
        {
            var thumb = Thumb;
            if (!thumb.Contains(e.Location))
                ScrollTo((int)((double)(e.Y - Viewport.Top - thumb.Height / 2) * MaximumScroll / Math.Max(1, Viewport.Height - thumb.Height)));
            _dragOrigin = e.Y;
            _dragOffset = _offset;
            Invalidate(Viewport);
        }
        if (_pressed != FooterAction.None || _dragOrigin is not null) Capture = true;
        AnimateHover();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragOrigin is { } origin)
            ScrollTo(_dragOffset + (int)((double)(e.Y - origin) * MaximumScroll / Math.Max(1, Viewport.Height - Thumb.Height)));
        var action = HitAction(e.Location);
        if (action == _hover) return;
        _hover = action;
        Cursor = action == FooterAction.None ? Cursors.Default : Cursors.Hand;
        AnimateHover();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = FooterAction.None;
        Cursor = Cursors.Default;
        AnimateHover();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var action = _pressed;
        Capture = false;
        if (action == HitAction(e.Location)) InvokeAction(action);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        if (_dragOrigin is not null) Invalidate(Viewport);
        bool wasPressed = _pressed != FooterAction.None;
        _dragOrigin = null;
        _pressed = FooterAction.None;
        if (wasPressed) AnimateHover();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: DismissAnimated(); break;
            case Keys.Up: ScrollTo(_offset - ScrollLineHeight); break;
            case Keys.Down: ScrollTo(_offset + ScrollLineHeight); break;
            case Keys.PageUp: ScrollTo(_offset - ScrollPageHeight); break;
            case Keys.PageDown: ScrollTo(_offset + ScrollPageHeight); break;
            case Keys.Home: ScrollTo(0); break;
            case Keys.End: ScrollTo(MaximumScroll); break;
            case Keys.Tab:
            case Keys.Shift | Keys.Tab:
                _keyboardAction = IsEnabled(FooterAction.Refresh) && (_keyboardAction == FooterAction.Configure
                    || (_keyboardAction == FooterAction.None && keyData == Keys.Tab))
                    ? FooterAction.Refresh : FooterAction.Configure;
                Invalidate(Footer);
                break;
            case Keys.Enter:
            case Keys.Space:
                InvokeAction(_keyboardAction);
                break;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
        return true;
    }

    private async void InvokeAction(FooterAction action)
    {
        if (action == FooterAction.Refresh && IsEnabled(action)) await _refresh();
        if (action == FooterAction.Configure)
        {
            Dismiss();
            _configure();
        }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is 0x001A or 0x0015 or 0x031A) // WM_SETTINGCHANGE, WM_SYSCOLORCHANGE, WM_THEMECHANGED
        {
            ApplyTheme();
            if (Visible) PositionPanel();
        }
    }

    private void DisposeFonts()
    {
        _emphasis.Dispose();
        _label.Dispose();
        _meta.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _hoverTimer.Dispose();
        if (_dpi != 0)
        {
            DisposeFonts();
            _dpi = 0;
        }
        foreach (var brush in _brushes.Values) brush.Dispose();
        _brushes.Clear();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] ref bool value, uint winIni);
}

// P/Invoke y constantes compartidos por el panel y el widget.
internal static class NativeMethods
{
    internal const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010;
    internal static readonly nint HwndTopmost = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = false)]
    internal static extern nint FindWindowEx(nint parent, nint after, string className, string? windowName);

    [DllImport("dwmapi.dll")]
    internal static extern int DwmFlush();
}
