using System.Runtime.InteropServices;
using Microsoft.Win32;
using static UsageTray.NativeMethods;

namespace UsageTray;

internal sealed partial class ProviderPanel : Form
{
    private const int WsExToolWindow = 0x80;
    // Duraciones parecidas a los flyouts de Wi-Fi/volumen de Windows 11.
    private const int OpenMilliseconds = 250, CloseMilliseconds = 160;
    internal static bool AnimationsEnabled = true;
    private const int DwmUseImmersiveDarkMode = 20, DwmCornerPreference = 33, DwmBorderColor = 34;
    private const uint SwpNoZOrder = 0x0004, SwpShowWindow = 0x0040;

    private readonly Func<Task> _refresh;
    private readonly Action _configure;
    private bool? _darkMode;
    private bool _dark, _refreshing, _positioning, _nativeBorder, _dismissing;
    private Rectangle? _anchor;
    private (Point Position, long Time)? _deactivation;
    private int _dpi, _offset, _wheelRemainder;
    private int? _dragOrigin;
    private int _dragOffset;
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
        var monitor = MonitorFromPoint(new NativePoint
        {
            X = bounds.Left + bounds.Width / 2,
            Y = bounds.Top + bounds.Height / 2
        }, nearest);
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

    private static int Scale(int value, int dpi) => (int)Math.Round(value * dpi / 96d);
    private int Px(int value) => Scale(value, _dpi);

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
        if (action == HitAction(e.Location)) _ = InvokeAction(action);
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
                _ = InvokeAction(_keyboardAction);
                break;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
        return true;
    }

    private async Task InvokeAction(FooterAction action)
    {
        if (action == FooterAction.Refresh && IsEnabled(action))
        {
            try { await _refresh(); }
            catch (Exception) { } // RefreshAllAsync ya refleja sus errores en el panel; aquí solo evita una tarea sin observar.
        }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(NativePoint point, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] ref bool value, uint winIni);
}
