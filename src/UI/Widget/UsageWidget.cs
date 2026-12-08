using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using static UsageTray.NativeMethods;

namespace UsageTray;

internal sealed partial class TrayApp
{
    private sealed class UsageWidget : Form
    {
        private const int ToolWindow = 0x80;
        private const int NoActivate = 0x08000000;
        private const int Layered = 0x80000;
        private const uint SwpNoOwnerZOrder = 0x0200;
        private const int GwlpHwndParent = -8;
        private const int GwlExStyle = -20;
        private const long WsExTransparent = 0x20;
        private const uint GwHwndPrev = 3;
        private const uint GwOwner = 4;
        private const uint EventSystemForeground = 0x0003;
        private const uint EventObjectReorder = 0x8004;
        private const uint WinEventOutOfContext = 0;
        private const uint WinEventSkipOwnProcess = 2;
        private const uint UlwAlpha = 2;
        private const byte AcSrcAlpha = 1;
        private const uint DwmwaCloaked = 14;

        private readonly TrayApp _tray;
        private readonly Dictionary<string, Image> _logos = LoadLogos();
        private readonly WinEventProc _winEvent;
        private readonly nint _foregroundHook;
        private readonly nint _reorderHook;
        private Font? _numberFont;
        private Font? _tagFont;
        private Rectangle _layerBounds;
        private int _layoutDpi;
        private int _layoutHeight;
        private int _rowsPerBlock = 1;
        private int _logoSize;
        private int[][] _blockColumnWidths = [];
        private int[][] _blockTagWidths = [];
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
        private long? _taskbarHiddenSince;
        private long? _fullscreenSince;
        private nint _fullscreenWindow;

        public UsageWidget(TrayApp tray)
        {
            _tray = tray;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            UpdateReading();
            _winEvent = OnWinEvent;
            _foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, _winEvent,
                0, 0, WinEventOutOfContext);
            _reorderHook = SetWinEventHook(EventObjectReorder, EventObjectReorder, 0, _winEvent,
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
            _layoutDpi = 0;
            _layoutHeight = 0;
            if (IsHandleCreated) UpdatePosition();
            else Render();
        }

        private void OnWinEvent(nint hook, uint eventType, nint window, int objectId, int childId,
            uint threadId, uint eventTime)
        {
            if (!_tray._closing && childId == 0 && (eventType == EventObjectReorder || objectId == 0))
                UpdatePosition();
        }

        public void UpdatePosition()
        {
            var providers = _tray.VisibleProviders;
            if (providers.Length == 0) { Hide(); return; }
            nint handle = Handle;
            var screen = Screen.PrimaryScreen ?? Screen.FromPoint(Point.Empty);
            nint tray = FindWindow("Shell_TrayWnd", null);
            var taskbar = new WindowRect();
            bool hasTaskbar = tray != 0 && GetWindowRect(tray, out taskbar);
            bool taskbarHidden = hasTaskbar && taskbar.Top >= screen.Bounds.Bottom - 2;
            nint foreground = GetForegroundWindow();
            var (fullscreenWindow, immediateHide) = FindFullscreenWindow(tray, foreground, screen.Bounds, taskbarHidden);
            bool hide = ShouldHide(taskbarHidden, fullscreenWindow, Environment.TickCount64) || immediateHide;
            if (hide)
            {
                _hover = false;
                _hoverLevel = 0;
                Hide();
                return;
            }

            // Conserva la última posición mientras la barra autooculta confirma su estado.
            if (taskbarHidden)
            {
                RaiseAboveTaskbar();
                return;
            }

            bool taskbarIsDark = IsDarkTaskbarTheme();
            bool dark = _tray._darkMode ?? taskbarIsDark;
            bool needsBackground = dark != taskbarIsDark;
            int taskbarHeight = hasTaskbar ? taskbar.Bottom - taskbar.Top : ScalePixel(48);
            bool twoRows = _tray._widgetLayout == WidgetLayout.TwoRows;
            // Mismo margen vertical que el resaltado de los iconos de la barra: 4 px lógicos arriba y abajo.
            int height = Math.Max(1, taskbarHeight - 2 * ScalePixel(4));
            int rowsPerBlock = twoRows ? 2 : 1;
            bool layoutChanged = _layoutDpi != DeviceDpi || _layoutHeight != height || _rowsPerBlock != rowsPerBlock;
            if (layoutChanged)
            {
                _layoutDpi = DeviceDpi;
                _layoutHeight = height;
                _rowsPerBlock = rowsPerBlock;
                _numberFont?.Dispose();
                _tagFont?.Dispose();
                int rowHeight = height / Math.Min(rowsPerBlock, providers.Length);
                _logoSize = Math.Clamp(rowHeight - ScalePixel(4), ScalePixel(8), ScalePixel(16));
                // Ajusta el contenido a la altura de cada fila en barras de tareas pequeñas.
                float numberPixels = Math.Clamp(rowHeight * (twoRows ? 0.75f : 0.70f), 9f * DeviceDpi / 96f, 15f * DeviceDpi / 96f);
                float tagPixels = Math.Clamp(rowHeight * 0.55f, 7f * DeviceDpi / 96f, (twoRows ? 10f : 10.5f) * DeviceDpi / 96f);
                _numberFont = new Font("Segoe UI", numberPixels, FontStyle.Bold, GraphicsUnit.Pixel);
                _tagFont = new Font("Segoe UI", tagPixels, FontStyle.Regular, GraphicsUnit.Pixel);
                using var measurement = new Bitmap(1, 1);
                using var graphics = Graphics.FromImage(measurement);
                using var format = StringFormat.GenericTypographic;
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float minColumnWidth = graphics.MeasureString("99%", _numberFont, PointF.Empty, format).Width;
                int blockCount = (providers.Length + rowsPerBlock - 1) / rowsPerBlock;
                _blockColumnWidths = new int[blockCount][];
                _blockTagWidths = new int[blockCount][];
                for (int b = 0; b < blockCount; b++)
                {
                    int first = b * rowsPerBlock;
                    int end = Math.Min(first + rowsPerBlock, providers.Length);
                    int colCount = 0;
                    for (int p = first; p < end; p++)
                        colCount = Math.Max(colCount, WidgetMetricCount(providers[p]));
                    var cols = new int[colCount];
                    var tags = new int[colCount];
                    for (int i = 0; i < colCount; i++)
                    {
                        float maxWidth = minColumnWidth;
                        string defaultTag = i switch
                        {
                            0 => Texts.WindowTag(MetricWindow.Session),
                            1 => Texts.WindowTag(MetricWindow.Weekly),
                            2 => Texts.WindowTag(MetricWindow.Monthly),
                            _ => ""
                        };
                        float maxTagWidth = defaultTag.Length > 0
                            ? graphics.MeasureString(defaultTag, _tagFont, PointF.Empty, format).Width : 0;
                        for (int p = first; p < end; p++)
                        {
                            var provider = providers[p];
                            if (i >= WidgetMetricCount(provider)) continue;
                            var metric = VisibleMetric(provider, i);
                            string text = provider.Reading.Error is not null && provider.UpdatedAt is null
                                ? (i == 0 ? "!" : "")
                                : metric?.Text ?? "--";
                            if (text.Length > 0)
                                maxWidth = Math.Max(maxWidth, graphics.MeasureString(text, _numberFont, PointF.Empty, format).Width);
                            string tag = Texts.WindowTag(metric?.Window);
                            if (tag.Length > 0)
                                maxTagWidth = Math.Max(maxTagWidth, graphics.MeasureString(tag, _tagFont, PointF.Empty, format).Width);
                        }
                        cols[i] = (int)Math.Ceiling(maxWidth);
                        tags[i] = (int)Math.Ceiling(maxTagWidth);
                    }
                    _blockColumnWidths[b] = cols;
                    _blockTagWidths[b] = tags;
                }
            }

            int width = ComputeWidgetWidth();
            nint notify = hasTaskbar ? FindWindowEx(tray, 0, "TrayNotifyWnd", null) : 0;
            var location = notify != 0 && GetWindowRect(notify, out var notification) && notification.Right > notification.Left
                ? new Point(notification.Left - width - ScalePixel(4), taskbar.Top + (taskbarHeight - height) / 2)
                : new Point(screen.Bounds.Right - width, screen.WorkingArea.Bottom - height);
            var bounds = new Rectangle(location, new Size(width, height));
            if (bounds != _layerBounds || bounds != Bounds || layoutChanged || dark != _dark || needsBackground != _needsBackground || !Visible)
            {
                _dark = dark;
                _needsBackground = needsBackground;
                _layerBounds = bounds;
                Render();
            }

            if (!Visible && !_layerBounds.IsEmpty)
                Show();
            RaiseAboveTaskbar();

            void RaiseAboveTaskbar()
            {
                // The widget can own the settings dialog, so preserve the popup z-order while it is open.
                if (_tray._configuring)
                    return;
                EnsureAboveTaskbar(handle, tray);
            }
        }

        private static bool IsWindowAbove(nint window, nint target)
        {
            for (nint current = GetWindow(target, GwHwndPrev); current != 0; current = GetWindow(current, GwHwndPrev))
                if (current == window)
                    return true;
            return false;
        }

        private static void EnsureAboveTaskbar(nint window, nint tray)
        {
            if (tray == 0)
            {
                SetWindowPos(window, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
                return;
            }
            // Owning the top-level widget by Shell_TrayWnd keeps it above the taskbar even when
            // the taskbar or shell flyouts (such as Quick Settings) are active.
            if (GetWindow(window, GwOwner) != tray)
                SetOwnerWindow(window, tray);
            // If the widget is already above the taskbar, leave its Z-order alone so it never
            // jumps on top of topmost overlays (such as Snipping Tool or screenshot capture overlays).
            if (IsWindowAbove(window, tray))
                return;
            nint aboveTray = GetWindow(tray, GwHwndPrev);
            if (aboveTray != 0 && aboveTray != window)
                SetWindowPos(window, aboveTray, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
            if (!IsWindowAbove(window, tray))
                SetWindowPos(window, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        }

        // Confirmación antes de ocultar por pantalla completa o barra autooculta.
        private const int HideDelayMilliseconds = 500;

        private bool ShouldHide(bool taskbarHidden, nint fullscreenWindow, long now)
        {
            if (!taskbarHidden) _taskbarHiddenSince = null;
            else _taskbarHiddenSince ??= now;
            if (fullscreenWindow == 0 || fullscreenWindow != _fullscreenWindow) _fullscreenSince = null;
            if (fullscreenWindow != 0) _fullscreenSince ??= now;
            _fullscreenWindow = fullscreenWindow;
            return (_taskbarHiddenSince is { } taskbarSince && now - taskbarSince >= HideDelayMilliseconds)
                || (_fullscreenSince is { } fullscreenSince && now - fullscreenSince >= HideDelayMilliseconds);
        }

        private static nint SetOwnerWindow(nint window, nint owner) =>
            SetWindowLongPtrW(window, GwlpHwndParent, owner);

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
            if (!ProviderPanel.SystemAnimations())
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
            double target = _hover ? 1 : 0;
            _hoverLevel = _hover
                ? Math.Min(1, _hoverLevel + elapsed / HoverMilliseconds)
                : Math.Max(0, _hoverLevel - elapsed / HoverMilliseconds);
            Render();
            if (_hoverLevel == target)
            {
                _hoverAnimating = false;
                return;
            }
            // Espera al siguiente fotograma de DWM y encola el siguiente paso para seguir procesando mensajes.
            DwmFlush();
            if (!IsDisposed) BeginInvoke(StepHover);
        }

        private static int WidgetMetricCount(ProviderState provider) =>
            provider.Definition.Id == "opencode" ? 3 : 2;

        private static UsageMetric? VisibleMetric(ProviderState provider, int index) =>
            provider.Reading.Metrics.Where(m => m.ShowInWidget).ElementAtOrDefault(index);

        private int MetricColumnWidth(int column, int tag) => column + (tag > 0 ? ScalePixel(1) + tag : 0);

        private int ComputeBlockWidth(int blockIndex)
        {
            var cols = _blockColumnWidths[blockIndex];
            var tags = _blockTagWidths[blockIndex];
            int innerGap = ScalePixel(6);
            int metricsWidth = Math.Max(0, cols.Length - 1) * innerGap;
            for (int i = 0; i < cols.Length; i++)
                metricsWidth += MetricColumnWidth(cols[i], tags[i]);
            return _logoSize + innerGap + metricsWidth;
        }

        private int ComputeWidgetWidth()
        {
            int blocks = _blockColumnWidths.Length;
            if (blocks == 0) return 0;
            int total = 2 * ScalePixel(8) + Math.Max(0, blocks - 1) * ScalePixel(18);
            for (int b = 0; b < blocks; b++)
                total += ComputeBlockWidth(b);
            return total;
        }

        private void Render()
        {
            if (_layerBounds.IsEmpty || _numberFont is null || _tagFont is null)
                return;

            var location = _layerBounds.Location;
            var size = _layerBounds.Size;
            nint dc = CreateCompatibleDC(0);
            if (dc == 0)
            {
                _layerBounds = Rectangle.Empty;
                return;
            }

            nint dib = 0;
            nint previous = 0;
            try
            {
                var header = new BitmapInfoHeader { Size = 40, Width = size.Width, Height = -size.Height,
                    Planes = 1, BitCount = 32 };
                dib = CreateDIBSection(dc, in header, 0, out nint pixels, 0, 0);
                if (dib == 0 || (previous = SelectObject(dc, dib)) == 0)
                {
                    _layerBounds = Rectangle.Empty;
                    return;
                }

                // GDI+ pinta directamente en el DIB con el alfa premultiplicado que requiere Win32.
                using (var bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, pixels))
                using (var graphics = Graphics.FromImage(bitmap))
                using (var alignment = StringFormat.GenericTypographic)
                using (var tagAlignment = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                {
                    alignment.Alignment = StringAlignment.Far;
                    alignment.LineAlignment = StringAlignment.Center;
                    graphics.Clear(Color.FromArgb(1, Color.Black));
                    graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    bool showBorder = _hover && !_needsBackground;
                    if (_hoverLevel > 0 || showBorder || _needsBackground)
                    {
                        graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        // Bordes alineados a píxel: sin esto el lado izquierdo y el inferior salen a media intensidad.
                        graphics.PixelOffsetMode = PixelOffsetMode.Half;
                        // Radio de 5 px lógicos, medido sobre el resaltado de los iconos de la barra; sin redondear
                        // al píxel para que a 125 % quede en 6,25 px como en Windows. El fondo forzado conserva el suyo.
                        float diameter = Math.Max(1f, Math.Min((_needsBackground ? 12 : 10) * DeviceDpi / 96f, Math.Min(size.Width, size.Height)));
                        if (_needsBackground)
                        {
                            using var outline = RoundedPath(new RectangleF(0, 0, size.Width, size.Height), diameter);
                            using var solid = new SolidBrush(_dark ? Color.FromArgb(32, 32, 32) : Color.WhiteSmoke);
                            graphics.FillPath(solid, outline);
                        }
                        else
                        {
                            // Como el resaltado de los iconos de Windows 11 (medido fotograma a fotograma en tema
                            // oscuro): un contorno de 1 px que aparece y desaparece de golpe con el cursor, y un relleno
                            // interior que se funde. Contorno del mismo tono que el relleno final (blanco ~6 %) salvo la
                            // línea superior, más clara (~10 %), que pasa al tono de los lados al bajar por las esquinas.
                            var inner = new RectangleF(1, 1, size.Width - 2, size.Height - 2);
                            Color side = _dark ? Color.FromArgb(15, Color.White) : Color.FromArgb(10, Color.Black);
                            if (showBorder)
                            {
                                using var ring = RoundedPath(new RectangleF(0, 0, size.Width, size.Height), diameter);
                                using (var hole = RoundedPath(inner, Math.Max(1f, diameter - 2)))
                                    ring.AddPath(hole, false);
                                ring.FillMode = FillMode.Alternate;
                                using var ringBrush = new LinearGradientBrush(new RectangleF(0, 0, 1, size.Height),
                                    side, side, LinearGradientMode.Vertical);
                                ringBrush.InterpolationColors = new ColorBlend
                                {
                                    Colors = [_dark ? Color.FromArgb(26, Color.White) : Color.FromArgb(60, Color.White),
                                        _dark ? Color.FromArgb(26, Color.White) : Color.FromArgb(60, Color.White), side, side],
                                    Positions = [0f, 1f / size.Height, Math.Min(0.99f, diameter / 2 / size.Height), 1f],
                                };
                                graphics.FillPath(ringBrush, ring);
                            }
                            if (_hoverLevel > 0)
                            {
                                using var interior = RoundedPath(inner, Math.Max(1f, diameter - 2));
                                using var fill = new SolidBrush(Color.FromArgb((int)Math.Round(side.A * _hoverLevel), side));
                                graphics.FillPath(fill, interior);
                            }
                        }
                        graphics.PixelOffsetMode = PixelOffsetMode.Default;

                        static GraphicsPath RoundedPath(RectangleF r, float d)
                        {
                            var path = new GraphicsPath();
                            path.AddArc(r.X, r.Y, d, d, 180, 90);
                            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                            path.CloseFigure();
                            return path;
                        }
                    }

                    var providers = _tray.VisibleProviders;
                    int rows = Math.Min(_rowsPerBlock, providers.Length);
                    int blockLeft = ScalePixel(8);
                    int blockGap = ScalePixel(18);
                    for (int b = 0; b < _blockColumnWidths.Length; b++)
                    {
                        int first = b * _rowsPerBlock;
                        int rowsInBlock = Math.Min(rows, providers.Length - first);
                        for (int r = 0; r < rowsInBlock; r++)
                        {
                            int top = r * size.Height / rows;
                            int bottom = (r + 1) * size.Height / rows;
                            DrawRow(providers[first + r], _blockColumnWidths[b], _blockTagWidths[b], blockLeft, top, bottom - top);
                        }
                        blockLeft += ComputeBlockWidth(b) + blockGap;
                    }

                    void DrawRow(ProviderState provider, int[] cols, int[] tags, int left, int top, int height)
                    {
                        _logos.TryGetValue($"{provider.Definition.IconPrefix}-{(_dark ? "dark" : "light")}", out var logo);
                        int logoSize = _logoSize;
                        int innerGap = ScalePixel(6);
                        if (logo is not null)
                        {
                            double scale = Math.Min((double)logoSize / logo.Width, (double)logoSize / logo.Height);
                            int logoWidth = (int)Math.Round(logo.Width * scale), logoHeight = (int)Math.Round(logo.Height * scale);
                            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            var destination = new Rectangle(left + (logoSize - logoWidth) / 2,
                                top + (height - logoHeight) / 2, logoWidth, logoHeight);
                            graphics.DrawImage(logo, destination);
                        }
                        else
                        {
                            using var labelFont = new Font("Segoe UI", ScalePixel(11), FontStyle.Bold, GraphicsUnit.Pixel);
                            using var labelBrush = new SolidBrush(_dark ? Color.WhiteSmoke : Color.FromArgb(28, 28, 28));
                            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                            graphics.DrawString(provider.Definition.Initials, labelFont, labelBrush,
                                new RectangleF(left - ScalePixel(2), top, logoSize + ScalePixel(4), height), center);
                        }

                        var muted = _dark ? Color.Silver : Color.DimGray;
                        float x = left + logoSize + innerGap;
                        if (provider.Reading.Error is not null && provider.UpdatedAt is null)
                        {
                            DrawText("!", _numberFont, new RectangleF(x, top, cols[0], height), alignment, muted);
                            return;
                        }

                        int metricCount = Math.Min(WidgetMetricCount(provider), cols.Length);
                        for (int i = 0; i < metricCount; i++)
                        {
                            var metric = VisibleMetric(provider, i);
                            var color = provider.Reading.Error is not null ? muted
                                : metric?.Percent is { } percent ? UsageColor(percent, _dark)
                                : _dark ? Color.WhiteSmoke : Color.FromArgb(28, 28, 28);
                            var column = new RectangleF(x, top, cols[i], height);
                            DrawText(metric?.Text ?? "--", _numberFont, column, alignment, color);
                            string tag = Texts.WindowTag(metric?.Window);
                            if (tag.Length > 0)
                                DrawText(tag, _tagFont, new RectangleF(column.Right + ScalePixel(1), top + ScalePixel(1),
                                    tags[i] + ScalePixel(2), height), tagAlignment, muted);
                            x += MetricColumnWidth(cols[i], tags[i]) + innerGap;
                        }
                    }

                    // Sombra común del número y de su etiqueta: 1 px desplazada, más tenue mientras se refresca.
                    void DrawText(string text, Font font, RectangleF rect, StringFormat format, Color color)
                    {
                        var shadow = rect;
                        shadow.Offset(0, ScalePixel(1));
                        using var shade = new SolidBrush(Color.FromArgb(_tray._refreshing ? 77 : 153,
                            _dark ? Color.Black : Color.White));
                        using var brush = new SolidBrush(color);
                        graphics.DrawString(text, font, shade, shadow, format);
                        graphics.DrawString(text, font, brush, rect, format);
                    }
                }

                var source = Point.Empty;
                var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = AcSrcAlpha };
                if (!UpdateLayeredWindow(Handle, 0, in location, in size, dc, in source, 0, in blend, UlwAlpha))
                    _layerBounds = Rectangle.Empty;
            }
            finally
            {
                if (previous != 0)
                    SelectObject(dc, previous);
                if (dib != 0)
                    DeleteObject(dib);
                DeleteDC(dc);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_foregroundHook != 0)
                    UnhookWinEvent(_foregroundHook);
                if (_reorderHook != 0)
                    UnhookWinEvent(_reorderHook);
                _numberFont?.Dispose();
                _tagFont?.Dispose();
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

        private static (nint Window, bool Immediate) FindFullscreenWindow(nint tray, nint foreground, Rectangle screen, bool taskbarHidden)
        {
            if (TryGetFullscreenWindow(foreground, screen, taskbarHidden, out bool immediate))
                return (foreground, immediate);

            if (tray == 0)
                return (0, false);

            // Some fullscreen overlays (such as Windows 11 Snipping Tool) put focus on a small
            // floating toolbar while the fullscreen capture canvas sits above Shell_TrayWnd.
            for (nint current = GetWindow(tray, GwHwndPrev); current != 0; current = GetWindow(current, GwHwndPrev))
                if (TryGetFullscreenWindow(current, screen, taskbarHidden, out immediate))
                    return (current, immediate);

            return (0, false);
        }

        private static bool TryGetFullscreenWindow(nint window, Rectangle screen, bool taskbarHidden, out bool immediate)
        {
            immediate = false;
            if (window == 0 || !IsWindowVisible(window) || (taskbarHidden && IsZoomed(window))
                || (GetExStyle(window) & WsExTransparent) != 0
                || !GetWindowRect(window, out var bounds)
                || !CoversScreen(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, screen))
                return false;

            GetWindowThreadProcessId(window, out uint pid);
            if (pid == Environment.ProcessId
                || (DwmGetWindowAttribute(window, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                return false;

            var name = new StringBuilder(256);
            GetClassName(window, name, name.Capacity);
            string className = name.ToString();

            string? processName = GetProcessName(pid);
            if (!IsFullscreenCandidate(className, processName))
                return false;

            immediate = IsCaptureOverlay(processName);
            return true;
        }

        private static bool IsCaptureOverlay(string? processName) =>
            processName is not null && (
                processName.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase)
                || processName.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase));

        private static long GetExStyle(nint window) =>
            GetWindowLongPtrW(window, GwlExStyle).ToInt64();

        private static bool CoversScreen(int left, int top, int right, int bottom, Rectangle screen) =>
            left <= screen.Left && top <= screen.Top && right >= screen.Right && bottom >= screen.Bottom;

        private static bool IsShellOnlyClass(string className) =>
            className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland"
                or "XamlExplorerHostIslandWindow" or "ControlCenterWindow" or "Shell_InputSwitchTopLevelWindow"
                or "Shell_Dialog" or "MultitaskingViewFrame" or "TaskListThumbnailWnd" or "TaskListOverlayWnd";

        // Procesos del shell que nunca cuentan como pantalla completa.
        private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "ShellHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
            "TextInputHost"
        };

        private static bool IsFullscreenCandidate(string className, string? processName)
        {
            if (IsShellOnlyClass(className))
                return false;

            if (string.IsNullOrEmpty(processName))
                return className != "Windows.UI.Core.CoreWindow";

            return !ShellProcesses.Contains(processName);
        }

        private static string? GetProcessName(uint pid)
        {
            if (pid == 0)
                return null;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                return process.ProcessName;
            }
            catch
            {
                return null;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, BitCount;
            public uint Compression, SizeImage;
            public int XPelsPerMeter, YPelsPerMeter;
            public uint ClrUsed, ClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendFunction
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        private delegate void WinEventProc(nint hook, uint eventType, nint window, int objectId, int childId,
            uint threadId, uint eventTime);

        [DllImport("user32.dll")]
        private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventProc callback,
            uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWinEvent(nint hook);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateLayeredWindow(nint window, nint destinationDc, in Point destination,
            in Size size, nint sourceDc, in Point source, uint colorKey, in BlendFunction blend, uint flags);

        [DllImport("gdi32.dll")]
        private static extern nint CreateCompatibleDC(nint dc);

        [DllImport("gdi32.dll")]
        private static extern nint CreateDIBSection(nint dc, in BitmapInfoHeader header, uint usage,
            out nint bits, nint section, uint offset);

        [DllImport("gdi32.dll")]
        private static extern nint SelectObject(nint dc, nint gdiObject);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(nint gdiObject);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(nint dc);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsZoomed(nint window);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = false)]
        private static extern nint FindWindow(string className, string? windowName);

        // Win32 writes a RECT (left, top, right, bottom) into the four integer fields.
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(nint window, out WindowRect rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowRect
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        private static extern nint GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = false)]
        private static extern int GetClassName(nint window, StringBuilder name, int maxCount);

        [DllImport("user32.dll")]
        private static extern nint GetWindow(nint window, uint command);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern nint SetWindowLongPtrW(nint window, int index, nint newValue);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern nint GetWindowLongPtrW(nint window, int index);
    }
}
