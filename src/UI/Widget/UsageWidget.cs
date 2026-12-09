using System.Runtime.InteropServices;
using static UsageTray.NativeMethods;

namespace UsageTray;

internal sealed partial class UsageWidget : Form
{
    private const int ToolWindow = 0x80;
    private const int NoActivate = 0x08000000;
    private const int Layered = 0x80000;
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectReorder = 0x8004;
    private const uint WinEventOutOfContext = 0;
    private const uint WinEventSkipOwnProcess = 2;

    // Costuras de prueba: por defecto consultan el escritorio real (barra, ventana en primer plano, tema, animaciones).
    internal static Func<Screen, TaskbarInfo> ReadTaskbar = TaskbarWatcher.Read;
    internal static Func<TaskbarInfo, Rectangle, (nint Window, bool Immediate)> FindFullscreen =
        (taskbar, screen) => TaskbarWatcher.FindFullscreenWindow(taskbar.Tray, GetForegroundWindow(), screen, taskbar.Hidden);
    internal static Func<nint, Rectangle?> NotifyArea = FindNotifyArea;
    internal static Func<bool> IsDarkTaskbar = () => TaskbarWatcher.IsDarkTaskbarTheme();
    internal static Func<bool> Animations = ProviderPanel.SystemAnimations;

    private readonly Func<WidgetState> _state;
    private readonly HideDelay _hideDelay = new();
    private readonly Dictionary<string, Image> _logos = LoadLogos();
    private readonly WinEventProc _winEvent;
    private readonly nint _foregroundHook;
    private readonly nint _reorderHook;
    private WidgetGeometry? _geometry;
    private bool _remeasure = true;
    private Rectangle _layerBounds;
    private bool _dark;
    private bool _needsBackground;
    private bool _hover;
    // Resaltado al pasar el ratón con fundido, como los iconos de la barra de tareas (0..1).
    // Medido sobre el resaltado de los iconos de la barra de Windows 11: fundido lineal de 83 ms en ambos sentidos
    // (ControlFasterAnimationDuration de WinUI).
    private const int HoverMilliseconds = 83;
    private double _hoverLevel;
    // Se avanza un paso por fotograma compuesto (DwmFlush), como Windows; un Timer de WinForms no baja de ~16 ms.
    private bool _hoverAnimating;
    private readonly System.Diagnostics.Stopwatch _hoverClock = new();

    public UsageWidget(Func<WidgetState> state)
    {
        _state = state;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
        UpdateReading();
        _winEvent = OnWinEvent;
        nint callback = Marshal.GetFunctionPointerForDelegate(_winEvent);
        _foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, callback,
            0, 0, WinEventOutOfContext);
        _reorderHook = SetWinEventHook(EventObjectReorder, EventObjectReorder, 0, callback,
            0, 0, WinEventOutOfContext | WinEventSkipOwnProcess);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= ToolWindow | NoActivate | Layered;
            return parameters;
        }
    }

    private int ScalePixel(int value) => (int)Math.Round(value * DeviceDpi / 96d);

    public void UpdateReading()
    {
        _remeasure = true;
        if (IsHandleCreated) UpdatePosition();
        else Render();
    }

    internal void OnWinEvent(nint hook, uint eventType, nint window, int objectId, int childId,
        uint threadId, uint eventTime)
    {
        var state = _state();
        if (!state.Closing && childId == 0 && (eventType == EventObjectReorder || objectId == 0))
            UpdatePosition();
    }

    public void UpdatePosition()
    {
        var state = _state();
        var providers = state.Providers;
        if (providers.Length == 0) { Hide(); return; }
        nint handle = Handle;
        var screen = Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty);
        var taskbar = ReadTaskbar(screen);
        var (fullscreenWindow, immediateHide) = FindFullscreen(taskbar, screen.Bounds);
        bool hide = _hideDelay.ShouldHide(taskbar.Hidden, fullscreenWindow, Environment.TickCount64) || immediateHide;
        if (hide)
        {
            _hover = false;
            _hoverLevel = 0;
            Hide();
            return;
        }

        // Conserva la última posición mientras la barra autooculta confirma su estado.
        if (taskbar.Hidden)
        {
            RaiseAboveTaskbar(handle, taskbar.Tray, state.Configuring);
            return;
        }

        bool taskbarIsDark = IsDarkTaskbar();
        bool dark = state.DarkMode ?? taskbarIsDark;
        bool needsBackground = dark != taskbarIsDark;
        int taskbarHeight = taskbar.Exists ? taskbar.Bounds.Bottom - taskbar.Bounds.Top : ScalePixel(48);
        bool twoRows = state.Layout == WidgetLayout.TwoRows;
        // Mismo margen vertical que el resaltado de los iconos de la barra: 4 px lógicos arriba y abajo.
        int height = Math.Max(1, taskbarHeight - 2 * ScalePixel(4));
        int rowsPerBlock = twoRows ? 2 : 1;
        bool layoutChanged = _remeasure || _geometry is null || _geometry.Dpi != DeviceDpi
            || _geometry.Height != height || _geometry.RowsPerBlock != rowsPerBlock;
        if (layoutChanged)
        {
            _geometry?.Dispose();
            _geometry = WidgetGeometry.Measure(providers, DeviceDpi, height, twoRows);
            _remeasure = false;
        }

        int width = _geometry!.Width;
        var bounds = PlaceWidget(taskbar, screen, width, height);
        if (bounds != _layerBounds || bounds != Bounds || layoutChanged || dark != _dark || needsBackground != _needsBackground || !Visible)
        {
            _dark = dark;
            _needsBackground = needsBackground;
            _layerBounds = bounds;
            Render();
        }

        if (!Visible && !_layerBounds.IsEmpty)
            Show();
        RaiseAboveTaskbar(handle, taskbar.Tray, state.Configuring);
    }

    private static void RaiseAboveTaskbar(nint handle, nint tray, bool configuring)
    {
        // The widget can own the settings dialog, so preserve the popup z-order while it is open.
        if (configuring)
            return;
        TaskbarWatcher.EnsureAboveTaskbar(handle, tray);
    }

    private Rectangle PlaceWidget(TaskbarInfo taskbar, Screen screen, int width, int height)
    {
        int taskbarHeight = taskbar.Bounds.Bottom - taskbar.Bounds.Top;
        var location = NotifyArea(taskbar.Exists ? taskbar.Tray : 0) is { } notification
            ? new Point(notification.Left - width - ScalePixel(4), taskbar.Bounds.Top + (taskbarHeight - height) / 2)
            : new Point(screen.Bounds.Right - width, screen.WorkingArea.Bottom - height);
        return new Rectangle(location, new Size(width, height));
    }

    // Área de notificación de la barra, si existe y tiene tamaño.
    private static Rectangle? FindNotifyArea(nint tray)
    {
        nint notify = tray != 0 ? FindWindowEx(tray, 0, "TrayNotifyWnd", null) : 0;
        return notify != 0 && GetWindowRect(notify, out var area) && area.Right > area.Left
            ? Rectangle.FromLTRB(area.Left, area.Top, area.Right, area.Bottom) : null;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        AnimateHover();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        AnimateHover();
    }

    private void AnimateHover()
    {
        if (!Animations())
        {
            _hoverLevel = _hover ? 1 : 0;
            Render();
            return;
        }
        if (_hoverAnimating || !IsHandleCreated) return;
        _hoverAnimating = true;
        _hoverClock.Restart();
        BeginInvoke(StepHover);
    }

    private void StepHover()
    {
        // Oculto (pantalla completa, barra autoocultable): la cadena termina sola sin pintar.
        if (IsDisposed || !Visible)
        {
            _hoverAnimating = false;
            return;
        }
        double elapsed = _hoverClock.Elapsed.TotalMilliseconds;
        _hoverClock.Restart();
        _hoverLevel = _hover
            ? Math.Min(1, _hoverLevel + elapsed / HoverMilliseconds)
            : Math.Max(0, _hoverLevel - elapsed / HoverMilliseconds);
        Render();
        if (_hover ? _hoverLevel >= 1 : _hoverLevel <= 0)
        {
            _hoverAnimating = false;
            return;
        }
        // Espera al siguiente fotograma de DWM y encola el siguiente paso para seguir procesando mensajes.
        _ = DwmFlush(); // Un fallo solo avanza sin esperar al compositor; el fundido sigue igual.
        if (!IsDisposed) BeginInvoke(StepHover);
    }

    private void Render()
    {
        if (_layerBounds.IsEmpty)
            return;
        var geometry = _geometry;
        if (geometry is null)
            return;

        var state = _state();
        if (!LayeredWindow.Present(Handle, _layerBounds, g => WidgetPainter.Paint(g, _layerBounds.Size, geometry,
                state.Providers, _logos, _dark, _needsBackground, _hover, _hoverLevel, state.Refreshing)))
            _layerBounds = Rectangle.Empty;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_foregroundHook != 0)
                UnhookWinEvent(_foregroundHook);
            if (_reorderHook != 0)
                UnhookWinEvent(_reorderHook);
            _geometry?.Dispose();
            foreach (var logo in _logos.Values) logo.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Dictionary<string, Image> LoadLogos()
    {
        var logos = new Dictionary<string, Image>();
        foreach (var provider in ProviderSources.All)
        foreach (var theme in new[] { "dark", "light" })
        {
            string extension = provider.Id is "claude" or "codex" ? "ico" : "png";
            string name = $"{provider.IconPrefix}-{theme}";
            using var stream = typeof(UsageWidget).Assembly.GetManifestResourceStream($"UsageTray.assets.{name}.{extension}");
            if (stream is null) continue;
            if (extension == "ico")
            {
                using var icon = new Icon(stream);
                logos[name] = icon.ToBitmap();
            }
            else
            {
                using var image = Image.FromStream(stream);
                logos[name] = new Bitmap(image);
            }
        }
        return logos;
    }

    private delegate void WinEventProc(nint hook, uint eventType, nint window, int objectId, int childId,
        uint threadId, uint eventTime);

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(uint eventMin, uint eventMax, nint module, nint callback,
        uint processId, uint threadId, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();
}
