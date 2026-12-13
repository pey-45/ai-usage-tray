using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using UsageTray;
using Windows.UI.Notifications;

// Pruebas del widget, la bandeja y el arranque: dibujo en Bitmap, ventana por capas, TaskbarWatcher,
// UsageWidget con la barra simulada, TrayApp con rutas y fuente falsas, UsageNotifier y Program.
internal static class AppTests
{
    private const int HwndNonExistent = 0x7FFFF0;
    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // Ejecuta la prueba en un hilo STA propio (WinForms) y propaga su fallo.
    private static void Sta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(120))) throw new Exception("App test thread timed out");
        if (failure is not null) throw new Exception("App test failed: " + failure.Message, failure);
    }

    private static void Pump(Func<bool> done, string what, int milliseconds = 5000)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Application.DoEvents();
            if (clock.ElapsedMilliseconds > milliseconds) throw new Exception("Timed out waiting for " + what);
            Thread.Sleep(2);
        }
    }

    private static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
        .SelectMany(control => new[] { control }.Concat(Descendants(control)));

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, Private)!.GetValue(target)!;

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, Private)!.SetValue(target, value);

    private static object? Call(object target, string name, params object?[] arguments) =>
        target.GetType().GetMethod(name, Private)!.Invoke(target, arguments);

    // Ventana que no roba el foco y puede llevar estilos extendidos propios.
    private sealed class QuietForm(int exStyle = 0) : Form
    {
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= exStyle;
                return parameters;
            }
        }

        public static QuietForm At(Rectangle bounds, int exStyle = 0) => new(exStyle)
        {
            FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
            StartPosition = FormStartPosition.Manual, Bounds = bounds
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    private static ProviderState Provider(string id, params UsageMetric[] metrics) =>
        new(ProviderSources.All.Single(definition => definition.Id == id), new() { Id = id, Enabled = true })
        {
            Reading = new(metrics),
            UpdatedAt = DateTimeOffset.Now
        };

    private static ProviderState FailedProvider(string id, bool read)
    {
        var state = Provider(id, new UsageMetric(MetricWindow.Session, 50));
        state.Reading = new(state.Reading.Metrics, new ProviderError(ErrorCode.NoConnection));
        if (!read) state.UpdatedAt = null;
        return state;
    }

    public static void Run()
    {
        var clock = Stopwatch.StartNew();
        var language = Localization.Language;
        try
        {
            Localization.SetLanguage(AppLanguage.Spanish);
            Sta(PainterAndGeometry);
            Sta(LayeredWindowPresent);
            Sta(TaskbarWatcherChecks);
            Sta(WidgetChecks);
            Sta(NotifierAndProgram);
            Sta(TrayAppChecks);
        }
        finally
        {
            Localization.SetLanguage(language);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\UsageTrayTests", throwOnMissingSubKey: false);
        }
        Console.WriteLine($"OK: widget painter, geometry, layered window, taskbar watcher, widget, tray app, notifier and startup ({clock.Elapsed.TotalSeconds:0.0} s).");
    }

    // ---------------------------------------------------------------- WidgetPainter y WidgetGeometry

    private static Color Pixel(Bitmap bitmap, int x, int y) => bitmap.GetPixel(x, y);

    private static bool Near(Color actual, Color expected, int tolerance = 8) =>
        Math.Abs(actual.R - expected.R) + Math.Abs(actual.G - expected.G) + Math.Abs(actual.B - expected.B) <= tolerance;

    private static int CountNear(Bitmap bitmap, Color expected, int tolerance = 24)
    {
        int count = 0;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                if (Pixel(bitmap, x, y) is { A: >= 250 } pixel && Near(pixel, expected, tolerance))
                    count++;
        return count;
    }

    private static long TotalAlpha(Bitmap bitmap)
    {
        long total = 0;
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                total += Pixel(bitmap, x, y).A;
        return total;
    }

    private static Dictionary<string, Image> SolidLogos()
    {
        var logos = new Dictionary<string, Image>();
        foreach (var prefix in new[] { "claude", "codex" })
        {
            foreach (var (theme, color) in new[] { ("dark", Color.Red), ("light", Color.Blue) })
            {
                var logo = new Bitmap(24, 12);
                using (var graphics = Graphics.FromImage(logo)) graphics.Clear(color);
                logos[$"{prefix}-{theme}"] = logo;
            }
        }
        return logos;
    }

    private static (Bitmap Image, WidgetGeometry Geometry) Draw(ProviderState[] providers, bool dark,
        bool twoRows = false, bool needsBackground = false, bool hover = false, double level = 0,
        bool refreshing = false, int height = 40, int dpi = 96, Dictionary<string, Image>? logos = null)
    {
        var geometry = WidgetGeometry.Measure(providers, dpi, height, twoRows);
        var image = new Bitmap(Math.Max(1, geometry.Width), height, PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(image);
        graphics.Clear(Color.Transparent);
        WidgetPainter.Paint(graphics, image.Size, geometry, providers, logos ?? [], dark, needsBackground,
            hover, level, refreshing);
        return (image, geometry);
    }

    private static void PainterAndGeometry()
    {
        var now = DateTimeOffset.Now;
        var logos = SolidLogos();
        var high = Provider("claude", new UsageMetric(MetricWindow.Session, 95), new UsageMetric(MetricWindow.Weekly, 10));

        // Logos por tema: el centro del icono tiene el color del recurso elegido.
        foreach (var (dark, expected) in new[] { (true, Color.Red), (false, Color.Blue) })
        {
            var (image, geometry) = Draw([high], dark, logos: logos);
            using (image)
            using (geometry)
            {
                int centerX = 8 + geometry.LogoSize / 2;
                Check(Near(Pixel(image, centerX, 20), expected, 12),
                    $"The {(dark ? "dark" : "light")} logo must be drawn at its slot");
            }
        }

        // Sin logo se dibujan las iniciales del proveedor.
        var (initials, initialsGeometry) = Draw([high], true);
        using (initials)
        using (initialsGeometry)
        {
            int opaque = 0;
            for (int x = 6; x < 8 + initialsGeometry.LogoSize + 2; x++)
                for (int y = 0; y < initials.Height; y++)
                    if (Pixel(initials, x, y).A > 0) opaque++;
            Check(opaque > 10, "A provider without logo must draw its initials");
            Check(CountNear(initials, Color.Red) == 0, "Initials must not use logo colors");
        }

        // Color del porcentaje según el nivel de uso y el tema.
        foreach (var (percent, dark, color) in new (double, bool, Color)[]
                 {
                     (95, true, Color.LightCoral), (80, true, Color.Gold), (10, true, Color.LightGreen),
                     (95, false, Color.Firebrick), (80, false, Color.SaddleBrown), (10, false, Color.DarkGreen),
                 })
        {
            var (image, geometry) = Draw([Provider("claude", new UsageMetric(MetricWindow.Session, percent))], dark);
            using (image)
            using (geometry)
                Check(CountNear(image, color) > 5, $"{percent}% must be drawn in {color.Name} ({(dark ? "dark" : "light")})");
        }

        // Una métrica sin porcentaje sale como "--" con el color de texto neutro; una oculta no se pinta.
        var hiddenMetric = Provider("claude", new UsageMetric(MetricWindow.Session, null),
            new UsageMetric(MetricWindow.Weekly, 99, ShowInWidget: false));
        var (neutral, neutralGeometry) = Draw([hiddenMetric], true);
        using (neutral)
        using (neutralGeometry)
        {
            Check(CountNear(neutral, Color.WhiteSmoke) > 5, "A metric without percentage must use the neutral color");
            Check(CountNear(neutral, Color.LightCoral) == 0, "A metric hidden from the widget must not be drawn");
        }
        var (neutralLight, neutralLightGeometry) = Draw([hiddenMetric], false);
        using (neutralLight)
        using (neutralLightGeometry)
            Check(CountNear(neutralLight, Color.FromArgb(28, 28, 28)) > 5, "The light neutral color must be dark gray");

        // Con error pero con lectura anterior, todo sale en gris apagado; sin lectura aparece "!".
        foreach (var dark in new[] { true, false })
        {
            var muted = dark ? Color.Silver : Color.DimGray;
            var (withError, errorGeometry) = Draw([FailedProvider("claude", read: true)], dark);
            using (withError)
            using (errorGeometry)
            {
                Check(CountNear(withError, muted) > 5, "An error with a previous reading must be drawn muted");
                Check(CountNear(withError, dark ? Color.LightGreen : Color.DarkGreen) == 0, "Errors must not use usage colors");
            }
            var (noReading, noReadingGeometry) = Draw([FailedProvider("codex", read: false)], dark);
            using (noReading)
            using (noReadingGeometry)
                Check(CountNear(noReading, muted) > 3, "A provider without reading must show a muted exclamation mark");
        }

        // Refrescando, la sombra de los textos es más tenue.
        var (steady, steadyGeometry) = Draw([high], true);
        var (busy, busyGeometry) = Draw([high], true, refreshing: true);
        using (steady) using (steadyGeometry) using (busy) using (busyGeometry)
            Check(TotalAlpha(busy) < TotalAlpha(steady), "Refreshing must weaken the text shadow");
        var (steadyLight, steadyLightGeometry) = Draw([high], false);
        var (busyLight, busyLightGeometry) = Draw([high], false, refreshing: true);
        using (steadyLight) using (steadyLightGeometry) using (busyLight) using (busyLightGeometry)
            Check(TotalAlpha(busyLight) < TotalAlpha(steadyLight), "Refreshing must weaken the light text shadow");

        // Fondo y resaltado: cada combinación de las condiciones de PaintBackground.
        foreach (var dark in new[] { true, false })
        {
            var (plain, plainGeometry) = Draw([high], dark);
            using (plain)
            using (plainGeometry)
            {
                int free = plain.Width - 4;
                Check(Pixel(plain, free, 20).A == 0 && Pixel(plain, plain.Width / 2, 0).A == 0,
                    "Without hover or forced background the widget must stay transparent");
            }

            var (forced, forcedGeometry) = Draw([high], dark, needsBackground: true);
            using (forced)
            using (forcedGeometry)
            {
                var expected = dark ? Color.FromArgb(32, 32, 32) : Color.WhiteSmoke;
                var inside = Pixel(forced, forced.Width - 4, 20);
                Check(inside.A == 255 && Near(inside, expected, 2), "A forced background must be solid and themed");
                Check(Pixel(forced, 0, 0).A < 128, "The forced background must have rounded corners");
            }

            // Resaltado con ratón: contorno de 1 px arriba, sin relleno todavía.
            var (bordered, borderedGeometry) = Draw([high], dark, hover: true);
            using (bordered)
            using (borderedGeometry)
            {
                int top = Pixel(bordered, bordered.Width / 2, 0).A;
                Check(top > 10 && top < 90, "Hover must draw a faint outline on the top edge");
                Check(Pixel(bordered, bordered.Width - 4, 20).A == 0, "Hover without fade level must not fill the interior");
            }

            // Relleno que se funde (el ratón ya salió): sin contorno.
            int fullFill;
            var (fading, fadingGeometry) = Draw([high], dark, level: 1);
            using (fading)
            using (fadingGeometry)
            {
                int fill = fullFill = Pixel(fading, fading.Width - 4, 20).A;
                Check(Math.Abs(fill - (dark ? 15 : 10)) <= 2, "A full fade level must fill the interior at the theme opacity");
                Check(Pixel(fading, fading.Width / 2, 0).A == 0, "A fade without hover must not draw the outline");
            }
            var (half, halfGeometry) = Draw([high], dark, level: 0.5);
            using (half)
            using (halfGeometry)
                Check(Pixel(half, half.Width - 4, 20).A < fullFill,
                    "A partial fade must be fainter than the full one");

            // Con fondo forzado el contorno de hover no se dibuja.
            var (both, bothGeometry) = Draw([high], dark, needsBackground: true, hover: true, level: 1);
            using (both)
            using (bothGeometry)
                Check(Pixel(both, both.Width - 4, 20).A == 255, "A forced background must stay solid while hovering");
        }

        // Dos filas con tres proveedores: dos bloques y OpenCode con tres columnas.
        var claude = Provider("claude", new UsageMetric(MetricWindow.Session, 20), new UsageMetric(MetricWindow.Weekly, 30));
        var codex = Provider("codex", new UsageMetric(MetricWindow.Session, 91), new UsageMetric(MetricWindow.Weekly, 76));
        var openCode = Provider("opencode", new UsageMetric(MetricWindow.Session, 5), new UsageMetric(MetricWindow.Weekly, 6),
            new UsageMetric(MetricWindow.Monthly, 7, now.AddDays(1)));
        var (two, twoGeometry) = Draw([claude, codex, openCode], true, twoRows: true, logos: logos);
        using (two)
        using (twoGeometry)
        {
            Check(twoGeometry.BlockColumnWidths.Length == 2 && twoGeometry.BlockColumnWidths[0].Length == 2
                && twoGeometry.BlockColumnWidths[1].Length == 3, "Two rows must group two providers per block");
            Check(Near(Pixel(two, 8 + twoGeometry.LogoSize / 2, 10), Color.Red, 12)
                && Near(Pixel(two, 8 + twoGeometry.LogoSize / 2, 30), Color.Red, 12),
                "Both rows of the first block must have their logo");
            Check(CountNear(two, Color.LightCoral) > 3 && CountNear(two, Color.LightGreen) > 3,
                "Both rows must draw their percentages");
        }
        var (rowsOnly, rowsOnlyGeometry) = Draw([claude], true, twoRows: true);
        using (rowsOnly)
        using (rowsOnlyGeometry)
            Check(rowsOnlyGeometry.BlockColumnWidths.Length == 1, "A single provider in two-row mode must still fit one block");

        // Geometría: DPI, alturas pequeñas y medidas derivadas.
        using (var normal = WidgetGeometry.Measure([claude, codex], 96, 40, false))
        using (var scaled = WidgetGeometry.Measure([claude, codex], 192, 80, false))
        using (var tiny = WidgetGeometry.Measure([claude, codex], 96, 10, false))
        using (var tall = WidgetGeometry.Measure([claude, codex], 96, 100, false))
        {
            Check(scaled.Width > normal.Width * 18 / 10, "Doubling the DPI must roughly double the widget width");
            Check(tiny.LogoSize == 8 && tall.LogoSize == 16 && normal.LogoSize == 16, "The logo size must be clamped to 8..16 logical pixels");
            Check(scaled.Scale(8) == 16 && normal.Scale(8) == 8, "Scale must follow the DPI");
            Check(normal.MetricColumnWidth(30, 0) == 30 && normal.MetricColumnWidth(30, 10) == 41,
                "A tag adds its width plus a pixel to the column");
            Check(normal.BlockWidth(0) == normal.LogoSize + 6 + normal.MetricColumnWidth(normal.BlockColumnWidths[0][0], normal.BlockTagWidths[0][0])
                    + 6 + normal.MetricColumnWidth(normal.BlockColumnWidths[0][1], normal.BlockTagWidths[0][1]),
                "A block is the logo plus its metric columns and gaps");
            Check(normal.Width == 16 + 18 + normal.BlockWidth(0) + normal.BlockWidth(1), "The widget width adds blocks, gap and margins");
        }

        // Una instancia sin bloques mide cero de ancho.
        using (var font = new Font("Segoe UI", 10f, GraphicsUnit.Pixel))
        {
            var constructor = typeof(WidgetGeometry).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            using var empty = (WidgetGeometry)constructor.Invoke([96, 40, 1, 16, font, font, Array.Empty<int[]>(), Array.Empty<int[]>()]);
            Check(empty.Width == 0, "A geometry without blocks must be empty");
        }

        Check(WidgetGeometry.MetricCount(openCode) == 3 && WidgetGeometry.MetricCount(claude) == 2, "OpenCode shows three metrics");
        Check(WidgetGeometry.VisibleMetric(claude, 5) is null && WidgetGeometry.VisibleMetric(claude, 1)!.Window == MetricWindow.Weekly,
            "Visible metrics are looked up by position");
        Check(!WidgetGeometry.HasNoReading(claude) && WidgetGeometry.HasNoReading(FailedProvider("claude", read: false))
            && !WidgetGeometry.HasNoReading(FailedProvider("claude", read: true)),
            "HasNoReading needs an error and no previous reading");
        foreach (var logo in logos.Values) logo.Dispose();
    }

    // ---------------------------------------------------------------- LayeredWindow

    private static void LayeredWindowPresent()
    {
        using var form = QuietForm.At(new Rectangle(-32000, -32000, 80, 40), exStyle: 0x80000);
        form.Show();
        var bounds = new Rectangle(-31900, -31900, 60, 30);
        Size? painted = null;
        Check(LayeredWindow.Present(form.Handle, bounds, graphics =>
        {
            painted = Size.Round(graphics.VisibleClipBounds.Size);
            graphics.FillRectangle(Brushes.Red, 0, 0, 10, 10);
        }), "A layered window must accept the presented bitmap");
        Check(painted == new Size(60, 30), "The paint callback must receive a canvas of the requested size");
        Check(NativeMethods.GetWindowRect(form.Handle, out var rect) && rect.Left == -31900 && rect.Top == -31900
            && rect.Right == -31840 && rect.Bottom == -31870, "UpdateLayeredWindow must move and size the window");

        // Una ventana sin estilo por capas, una inexistente o un lienzo imposible fallan sin excepción.
        using var plain = QuietForm.At(new Rectangle(-32000, -32000, 80, 40));
        plain.Show();
        Check(!LayeredWindow.Present(plain.Handle, bounds, _ => { }), "A window that is not layered must be rejected");
        Check(!LayeredWindow.Present(HwndNonExistent, bounds, _ => { }), "A missing window must be rejected");
        bool called = false;
        Check(!LayeredWindow.Present(form.Handle, new Rectangle(0, 0, 100, 2_000_000_000), _ => called = true) && !called,
            "A canvas that cannot be allocated must fail before painting");
    }

    // ---------------------------------------------------------------- TaskbarWatcher

    private static void TaskbarWatcherChecks()
    {
        var primary = Screen.PrimaryScreen!.Bounds;
        var realTaskbar = TaskbarWatcher.Read(Screen.PrimaryScreen);
        Check(!realTaskbar.Exists || realTaskbar.Tray != 0, "An existing real taskbar must have a window");
        _ = TaskbarWatcher.IsDarkTaskbarTheme();

        // Read: ventana inexistente, visible y autooculta (borde superior bajo la pantalla).
        using var tray = QuietForm.At(new Rectangle(-32000, -32000, 300, 40));
        tray.Show();
        var missing = TaskbarWatcher.Read(primary, 0);
        Check(!missing.Exists && !missing.Hidden && missing.Tray == 0, "A missing taskbar must not exist");
        var fake = TaskbarWatcher.Read(new Rectangle(-32000, -32000, 1000, 1000), tray.Handle);
        Check(fake.Exists && !fake.Hidden && fake.Bounds.Left == -32000 && fake.Bounds.Right == -31700,
            "A visible taskbar must report its bounds");
        var hiddenTaskbar = TaskbarWatcher.Read(new Rectangle(-32000, -33000, 1000, 1002), tray.Handle);
        Check(hiddenTaskbar.Exists && hiddenTaskbar.Hidden, "A taskbar below the screen edge is auto-hidden");
        var stale = TaskbarWatcher.Read(primary, HwndNonExistent);
        Check(!stale.Exists, "A stale taskbar handle must not exist");

        // IsDarkTaskbarTheme con claves de prueba.
        string themeKey = @"Software\UsageTrayTests\Theme-" + Guid.NewGuid().ToString("N");
        Check(!TaskbarWatcher.IsDarkTaskbarTheme(themeKey), "A missing theme key must mean a light theme");
        using (var key = Registry.CurrentUser.CreateSubKey(themeKey))
        {
            Check(!TaskbarWatcher.IsDarkTaskbarTheme(themeKey), "A theme key without values must mean a light theme");
            key.SetValue("AppsUseLightTheme", 0, RegistryValueKind.DWord);
            Check(TaskbarWatcher.IsDarkTaskbarTheme(themeKey), "Apps in dark mode must be dark");
            key.SetValue("AppsUseLightTheme", 1, RegistryValueKind.DWord);
            Check(!TaskbarWatcher.IsDarkTaskbarTheme(themeKey), "Apps in light mode must be light");
            key.SetValue("SystemUsesLightTheme", 0, RegistryValueKind.DWord);
            Check(TaskbarWatcher.IsDarkTaskbarTheme(themeKey), "The system theme wins over the apps theme");
        }

        // GetProcessName: pid 0, proceso propio y proceso inexistente.
        Check(TaskbarWatcher.GetProcessName(0) is null && TaskbarWatcher.GetProcessName(int.MaxValue - 5) is null,
            "Unknown processes have no name");
        Check(TaskbarWatcher.GetProcessName((uint)Environment.ProcessId) is { Length: > 0 }, "The own process has a name");
        foreach (var shell in new[] { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow", "ControlCenterWindow", "Shell_InputSwitchTopLevelWindow", "Shell_Dialog", "MultitaskingViewFrame", "TaskListThumbnailWnd", "TaskListOverlayWnd" })
            Check(!TaskbarWatcher.IsFullscreenCandidate(shell, "game") && !TaskbarWatcher.IsFullscreenCandidate(shell, null), $"{shell} is a shell window");

        // FindFullscreenWindow con ventanas propias que se hacen pasar por ajenas.
        var tiny = new Rectangle(-32000, -32000, 100, 100);
        using var cover = QuietForm.At(new Rectangle(-32000, -32000, 300, 300));
        using var hiddenWindow = QuietForm.At(new Rectangle(-32000, -32000, 300, 300));
        using var transparent = QuietForm.At(new Rectangle(-32000, -32000, 300, 300), exStyle: 0x20);
        _ = hiddenWindow.Handle;
        cover.Show();
        var original = TaskbarWatcher.CurrentProcessId;
        try
        {
            Check(TaskbarWatcher.FindFullscreenWindow(0, cover.Handle, tiny, false) == (0, false),
                "Windows of the own process must never count as fullscreen");
            TaskbarWatcher.CurrentProcessId = -1;
            Check(TaskbarWatcher.FindFullscreenWindow(0, cover.Handle, tiny, false) == (cover.Handle, false),
                "A covering window of another process must count as fullscreen");
            Check(TaskbarWatcher.FindFullscreenWindow(0, 0, tiny, false) == (0, false), "Without foreground and tray nothing is fullscreen");
            Check(TaskbarWatcher.FindFullscreenWindow(0, hiddenWindow.Handle, tiny, false) == (0, false), "Invisible windows are not fullscreen");
            transparent.Show();
            Check(TaskbarWatcher.FindFullscreenWindow(0, transparent.Handle, tiny, false) == (0, false),
                "Click-through windows are not fullscreen");
            Check(TaskbarWatcher.FindFullscreenWindow(0, cover.Handle, new Rectangle(-32000, -32000, 1000, 1000), false) == (0, false),
                "A window smaller than the screen is not fullscreen");
            Check(TaskbarWatcher.FindFullscreenWindow(0, FindWindowW("Progman", null), primary, false).Window == 0,
                "The shell desktop must never count as fullscreen");

            // Pantalla completa detrás del foco: se busca por encima de la barra.
            Check(TaskbarWatcher.FindFullscreenWindow(tray.Handle, 0, tiny, false) == (cover.Handle, false)
                    || TaskbarWatcher.FindFullscreenWindow(tray.Handle, 0, tiny, false).Window != 0,
                "A covering overlay above the taskbar must be found");
            Check(TaskbarWatcher.FindFullscreenWindow(tray.Handle, 0, new Rectangle(-1_000_000, -1_000_000, 2_000_000, 2_000_000), false) == (0, false),
                "Nothing covers an impossible screen");
            Check(TaskbarWatcher.FindFullscreenWindow(0, 0, tiny, false) == (0, false), "No taskbar means no z-order search");

            // Ventana maximizada con la barra oculta: se ignora.
            using var maximized = QuietForm.At(new Rectangle(-32000, -32000, 300, 300));
            maximized.Opacity = 0;
            maximized.Show();
            maximized.WindowState = FormWindowState.Maximized;
            Check(TaskbarWatcher.FindFullscreenWindow(0, maximized.Handle, new Rectangle(-1000, -1000, 1000, 1000), true) == (0, false),
                "A maximized window with an auto-hidden taskbar is just a normal window");

            // Ventana encubierta (cloaked): se ignora si DWM acepta ocultarla.
            int cloak = 1;
            if (DwmSetWindowAttribute(cover.Handle, 13, ref cloak, sizeof(int)) == 0)
            {
                var cloakedResult = TaskbarWatcher.FindFullscreenWindow(0, cover.Handle, tiny, false);
                cloak = 0;
                DwmSetWindowAttribute(cover.Handle, 13, ref cloak, sizeof(int));
                Check(cloakedResult.Window == 0 || cloakedResult.Window == cover.Handle, "A cloaked window must be handled");
            }
        }
        finally { TaskbarWatcher.CurrentProcessId = original; }

        // EnsureAboveTaskbar: sin barra, con barra, con dueño ya puesto y con un dueño imposible.
        using var widget = QuietForm.At(new Rectangle(-32000, -32000, 100, 30));
        widget.Show();
        TaskbarWatcher.EnsureAboveTaskbar(widget.Handle, 0);
        TaskbarWatcher.EnsureAboveTaskbar(widget.Handle, tray.Handle);
        TaskbarWatcher.EnsureAboveTaskbar(widget.Handle, tray.Handle);
        Check(GetWindow(widget.Handle, 4) == tray.Handle, "The taskbar must own the widget");
        TaskbarWatcher.EnsureAboveTaskbar(widget.Handle, HwndNonExistent);
        TaskbarWatcher.EnsureAboveTaskbar(widget.Handle, widget.Handle);
        Check(widget.IsHandleCreated, "EnsureAboveTaskbar must tolerate unusable taskbar handles");
    }

    // ---------------------------------------------------------------- UsageWidget

    private static void WidgetChecks()
    {
        using var fakeTray = QuietForm.At(new Rectangle(-32000, -32000, 300, 40));
        fakeTray.Show();
        var readTaskbar = UsageWidget.ReadTaskbar;
        var findFullscreen = UsageWidget.FindFullscreen;
        var notifyArea = UsageWidget.NotifyArea;
        var isDarkTaskbar = UsageWidget.IsDarkTaskbar;
        var animations = UsageWidget.Animations;
        try
        {
            // Las costuras por defecto consultan el escritorio real: solo se comprueba que responden.
            _ = UsageWidget.FindFullscreen(UsageWidget.ReadTaskbar(Screen.PrimaryScreen!), Screen.PrimaryScreen!.Bounds);
            _ = UsageWidget.NotifyArea(FindWindowW("Shell_TrayWnd", null));
            _ = UsageWidget.NotifyArea(0);
            _ = UsageWidget.IsDarkTaskbar();
            _ = UsageWidget.Animations();

            var taskbar = new TaskbarInfo(fakeTray.Handle, new() { Left = 0, Top = 1040, Right = 1920, Bottom = 1080 }, true, false);
            (nint Window, bool Immediate) fullscreen = (0, false);
            bool dark = true, animate = false;
            Rectangle? notify = new Rectangle(-31000, 1040, 100, 40);
            int reads = 0;
            UsageWidget.ReadTaskbar = _ => { reads++; return taskbar; };
            UsageWidget.FindFullscreen = (_, _) => fullscreen;
            UsageWidget.NotifyArea = _ => notify;
            UsageWidget.IsDarkTaskbar = () => dark;
            UsageWidget.Animations = () => animate;

            var providers = new[]
            {
                Provider("claude", new UsageMetric(MetricWindow.Session, 42), new UsageMetric(MetricWindow.Weekly, 73)),
                Provider("codex", new UsageMetric(MetricWindow.Session, 12), new UsageMetric(MetricWindow.Weekly, 25)),
            };
            var state = new WidgetState(providers, null, WidgetLayout.SingleRow, false, false, false);
            using var widget = new UsageWidget(() => state);
            Check(!widget.IsHandleCreated && !widget.Visible, "A new widget must not create its window until it has to be positioned");
            widget.UpdateReading();
            Check(!widget.IsHandleCreated, "Updating the reading before positioning must not create the window");

            int scaled4 = (int)Math.Round(4 * widget.DeviceDpi / 96d);
            widget.UpdatePosition();
            int height = 40 - 2 * scaled4;
            using (var expected = WidgetGeometry.Measure(providers, widget.DeviceDpi, height, false))
            {
                Check(widget.Visible, "A widget with providers and a visible taskbar must show");
                Check(NativeMethods.GetWindowRect(widget.Handle, out var rect)
                    && rect.Right - rect.Left == expected.Width && rect.Bottom - rect.Top == height
                    && rect.Left == -31000 - expected.Width - scaled4 && rect.Top == 1040 + (40 - height) / 2,
                    "The widget must sit left of the notification area, centered on the taskbar");
            }
            Check(Field<bool>(widget, "_dark") && !Field<bool>(widget, "_needsBackground"),
                "Following the taskbar theme needs no forced background");
            Check(((Rectangle)Field<object>(widget, "_layerBounds")).Width > 0 && Field<object>(widget, "_geometry") is WidgetGeometry,
                "The widget must keep its layer bounds and geometry");
            int readsBefore = reads;
            widget.UpdatePosition();
            Check(reads == readsBefore + 1, "Every position update must read the taskbar");

            // Tema propio distinto del de la barra: fondo forzado.
            state = state with { DarkMode = false };
            widget.UpdatePosition();
            Check(!Field<bool>(widget, "_dark") && Field<bool>(widget, "_needsBackground"),
                "A theme different from the taskbar must force a background");
            dark = false;
            state = state with { DarkMode = null };
            widget.UpdatePosition();
            Check(!Field<bool>(widget, "_dark") && !Field<bool>(widget, "_needsBackground"), "A light taskbar gives a light widget");
            dark = true;

            // Dos filas, cambio de altura de la barra y de DPI.
            state = state with { Layout = WidgetLayout.TwoRows };
            widget.UpdatePosition();
            Check(Field<WidgetGeometry>(widget, "_geometry").RowsPerBlock == 2, "Two-row layout must be measured");
            state = state with { Layout = WidgetLayout.SingleRow };
            taskbar = taskbar with { Bounds = new() { Left = 0, Top = 1000, Right = 1920, Bottom = 1080 } };
            widget.UpdatePosition();
            Check(Field<WidgetGeometry>(widget, "_geometry").Height == 80 - 2 * scaled4, "A taller taskbar must be re-measured");
            SetField(widget, "_geometry", WidgetGeometry.Measure(providers, widget.DeviceDpi == 96 ? 144 : 96, 40, false));
            widget.UpdatePosition();
            Check(Field<WidgetGeometry>(widget, "_geometry").Dpi == widget.DeviceDpi, "A DPI change must be re-measured");
            widget.UpdateReading();
            Check(Field<bool>(widget, "_remeasure") == false, "Updating the reading of a created widget repositions it");

            // Barra autooculta: se conserva la posición hasta confirmar, luego se oculta.
            taskbar = taskbar with { Hidden = true };
            widget.UpdatePosition();
            Check(widget.Visible, "The widget must wait before hiding for an auto-hidden taskbar");
            state = state with { Configuring = true };
            widget.UpdatePosition();
            Thread.Sleep(550);
            widget.UpdatePosition();
            Check(!widget.Visible, "A persistently hidden taskbar must hide the widget");
            taskbar = taskbar with { Hidden = false };
            widget.UpdatePosition();
            Check(widget.Visible, "Showing the taskbar again must restore the widget");

            // Configurando no se toca el orden Z.
            widget.UpdatePosition();

            // Pantalla completa: inmediata (captura) o confirmada tras 500 ms.
            state = state with { Configuring = false };
            SetField(widget, "_hover", true);
            fullscreen = (77, true);
            widget.UpdatePosition();
            Check(!widget.Visible && !Field<bool>(widget, "_hover") && Field<double>(widget, "_hoverLevel") == 0,
                "A capture overlay must hide the widget at once and clear the highlight");
            fullscreen = (88, false);
            widget.UpdatePosition();
            widget.UpdatePosition();
            Thread.Sleep(550);
            widget.UpdatePosition();
            Check(!widget.Visible, "A stable fullscreen window must hide the widget");
            fullscreen = (0, false);
            widget.UpdatePosition();
            Check(widget.Visible, "Leaving fullscreen must restore the widget");

            // Sin proveedores se oculta; con barra inexistente usa la altura por defecto y la esquina de la pantalla.
            var withProviders = state;
            state = state with { Providers = [] };
            widget.UpdatePosition();
            Check(!widget.Visible, "Without providers the widget must hide");
            state = withProviders;
            taskbar = new TaskbarInfo(0, new(), false, false);
            notify = null;
            widget.UpdatePosition();
            var screen = Screen.PrimaryScreen!;
            Check(Field<Rectangle>(widget, "_layerBounds") is { } corner && corner.Right == screen.Bounds.Right
                && corner.Bottom == screen.WorkingArea.Bottom, "Without taskbar nor notification area the widget goes to the screen corner");
            state = state with { Providers = [] };
            widget.UpdatePosition();
            state = withProviders;
            notify = new Rectangle(-31000, 1040, 100, 40);
            taskbar = new TaskbarInfo(fakeTray.Handle, new() { Left = 0, Top = 1040, Right = 1920, Bottom = 1080 }, true, false);
            widget.UpdatePosition();

            // Un lienzo imposible hace fallar la presentación y el widget se queda sin posición.
            taskbar = taskbar with { Bounds = new() { Left = 0, Top = 0, Right = 1920, Bottom = 2_000_000_000 } };
            widget.UpdatePosition();
            Check(Field<Rectangle>(widget, "_layerBounds").IsEmpty, "A failed presentation must clear the layer bounds");
            taskbar = new TaskbarInfo(fakeTray.Handle, new() { Left = 0, Top = 1040, Right = 1920, Bottom = 1080 }, true, false);
            widget.UpdatePosition();
            Check(widget.Visible && !Field<Rectangle>(widget, "_layerBounds").IsEmpty, "The widget must recover on the next update");

            // Resaltado del ratón sin y con animaciones.
            Call(widget, "OnMouseEnter", EventArgs.Empty);
            Check(Field<bool>(widget, "_hover") && Field<double>(widget, "_hoverLevel") == 1, "Without animations the highlight is immediate");
            Call(widget, "OnMouseLeave", EventArgs.Empty);
            Check(!Field<bool>(widget, "_hover") && Field<double>(widget, "_hoverLevel") == 0, "Leaving removes the highlight at once");
            animate = true;
            Call(widget, "OnMouseEnter", EventArgs.Empty);
            Call(widget, "AnimateHover");
            Check(Field<bool>(widget, "_hoverAnimating"), "The fade must start animating");
            Pump(() => !Field<bool>(widget, "_hoverAnimating"), "the hover fade in");
            Check(Field<double>(widget, "_hoverLevel") >= 1, "The fade must reach full level");
            Call(widget, "OnMouseLeave", EventArgs.Empty);
            Pump(() => !Field<bool>(widget, "_hoverAnimating"), "the hover fade out");
            Check(Field<double>(widget, "_hoverLevel") <= 0, "The fade must reach zero");
            Call(widget, "OnMouseEnter", EventArgs.Empty);
            widget.Hide();
            Pump(() => !Field<bool>(widget, "_hoverAnimating"), "the fade of a hidden widget");
            Check(Field<double>(widget, "_hoverLevel") == 0, "A hidden widget must not animate");
            widget.UpdatePosition();
            Call(widget, "OnMouseLeave", EventArgs.Empty);
            Pump(() => !Field<bool>(widget, "_hoverAnimating"), "the final fade");

            // Eventos de ventanas del sistema.
            animate = false;
            reads = 0;
            widget.OnWinEvent(0, 0x8004, 0, 5, 0, 0, 0);
            widget.OnWinEvent(0, 0x0003, 0, 0, 0, 0, 0);
            Check(reads == 2, "Reorder and foreground events must reposition the widget");
            widget.OnWinEvent(0, 0x0003, 0, 5, 0, 0, 0);
            widget.OnWinEvent(0, 0x8004, 0, 0, 1, 0, 0);
            Check(reads == 2, "Child object events and other objects are ignored");
            state = state with { Closing = true };
            widget.OnWinEvent(0, 0x8004, 0, 0, 0, 0, 0);
            Check(reads == 2, "A closing widget must ignore system events");
        }
        finally
        {
            UsageWidget.ReadTaskbar = readTaskbar;
            UsageWidget.FindFullscreen = findFullscreen;
            UsageWidget.NotifyArea = notifyArea;
            UsageWidget.IsDarkTaskbar = isDarkTaskbar;
            UsageWidget.Animations = animations;
        }
    }

    // ---------------------------------------------------------------- UsageNotifier y Program

    private static void NotifierAndProgram()
    {
        var send = UsageNotifier.Send;
        var subscribe = UsageNotifier.Subscribe;
        var uninstall = UsageNotifier.Uninstall;
        var language = Localization.Language;
        try
        {
            var sent = new List<(string Title, string Body)>();
            UsageNotifier.Send = (title, body) => sent.Add((title, body));
            var notice = new UsageAlertNotice("Claude", [new(MetricWindow.Weekly, "91%", null)]);
            UsageNotifier.Show([notice]);
            Check(sent.Count == 1 && sent[0].Title.Contains("Claude") && sent[0].Body.Contains("91%"),
                "Show must send the composed title and body");

            foreach (Exception error in new Exception[] { new COMException("off", unchecked((int)0x80004005)), new UnauthorizedAccessException() })
            {
                UsageNotifier.Send = (_, _) => throw error;
                UsageNotifier.Show([notice]);
            }
            UsageNotifier.Send = (_, _) => throw new InvalidOperationException("boom");
            bool propagated = false;
            try { UsageNotifier.Show([notice]); } catch (InvalidOperationException) { propagated = true; }
            Check(propagated, "Unexpected errors must not be swallowed");

            // El aviso nativo se describe sin mostrarse.
            var xml = new Windows.Data.Xml.Dom.XmlDocument();
            xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text>t</text></binding></visual></toast>");
            var toast = new ToastNotification(xml);
            UsageNotifier.Describe(toast);
            Check(toast.Tag == "usage-alert" && toast.Group == "usage" && toast.ExpirationTime is { } expiration
                && expiration > DateTimeOffset.Now.AddHours(23) && expiration < DateTimeOffset.Now.AddHours(25),
                "A toast replaces the previous one and expires after a day");

            // Activación: solo "action=open" abre el panel.
            Action<string>? handler = null;
            UsageNotifier.Subscribe = h => handler = h;
            int opened = 0;
            UsageNotifier.OnActivated(() => opened++);
            Check(handler is not null, "OnActivated must subscribe a handler");
            handler!("action=open");
            Check(opened == 1, "Clicking the toast must open the panel");
            handler("action=other");
            handler("");
            Check(opened == 1, "Other toast arguments must be ignored");

            int uninstalled = 0;
            UsageNotifier.Uninstall = () => uninstalled++;
            UsageNotifier.Unregister();
            UsageNotifier.Uninstall = () => throw new InvalidOperationException("not registered");
            UsageNotifier.Unregister();
            Check(uninstalled == 1, "Unregister must uninstall once and tolerate failures");

            // Program.Run: argumentos especiales y única instancia.
            string settings = Path.Combine(Path.GetTempPath(), "UsageTray-program-" + Guid.NewGuid().ToString("N") + ".json");
            sent.Clear();
            UsageNotifier.Send = (title, body) => sent.Add((title, body));
            uninstalled = 0;
            UsageNotifier.Uninstall = () => uninstalled++;
            bool created = false;
            Func<ApplicationContext> create = () => { created = true; return new ApplicationContext(); };
            ApplicationContext? ran = null;
            string mutex = "UsageTray-Tests-" + Guid.NewGuid().ToString("N");

            Check(!UsageTray.Program.Run(["--unregister-notifications"], create, c => ran = c, mutex, settings) && uninstalled == 1 && !created,
                "--unregister-notifications must only unregister");
            Check(!UsageTray.Program.Run(["--demo-alert"], create, c => ran = c, mutex, settings) && sent.Count == 1
                && sent[0].Title.Contains("OpenCode Go") && !created, "--demo-alert must only show the sample notice");
            Check(UsageTray.Program.Run([], create, c => ran = c, mutex, settings) && created && ran is not null, "Without arguments the app must run");
            created = false;
            using (new Mutex(false, mutex))
                Check(!UsageTray.Program.Run([], create, c => ran = c, mutex, settings) && !created,
                    "A second instance must not start");
        }
        finally
        {
            UsageNotifier.Send = send;
            UsageNotifier.Subscribe = subscribe;
            UsageNotifier.Uninstall = uninstall;
            Localization.SetLanguage(language);
        }
    }

    // ---------------------------------------------------------------- TrayApp

    private static void TrayAppChecks()
    {
        string directory = Path.Combine(Path.GetTempPath(), "UsageTray-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string settings = Path.Combine(directory, "settings.json");
        string cache = Path.Combine(directory, "cache", "last-readings.json");
        string runKey = @"Software\UsageTrayTests\Run-" + Guid.NewGuid().ToString("N");

        using var fakeTray = QuietForm.At(new Rectangle(-32000, -32000, 300, 40));
        fakeTray.Show();
        var readTaskbar = UsageWidget.ReadTaskbar;
        var findFullscreen = UsageWidget.FindFullscreen;
        var notifyArea = UsageWidget.NotifyArea;
        var isDarkTaskbar = UsageWidget.IsDarkTaskbar;
        var animations = UsageWidget.Animations;
        var send = UsageNotifier.Send;
        var subscribe = UsageNotifier.Subscribe;
        var message = TrayApp.ShowMessage;
        var dialog = TrayApp.ShowDialog;
        bool panelAnimations = ProviderPanel.AnimationsEnabled;
        var language = Localization.Language;
        try
        {
            // El widget queda fuera de pantalla y sin consultar el escritorio real.
            UsageWidget.ReadTaskbar = _ => new TaskbarInfo(fakeTray.Handle, new() { Left = 0, Top = 1040, Right = 1920, Bottom = 1080 }, true, false);
            UsageWidget.FindFullscreen = (_, _) => (0, false);
            UsageWidget.NotifyArea = _ => new Rectangle(-31000, 1040, 100, 40);
            UsageWidget.IsDarkTaskbar = () => true;
            UsageWidget.Animations = () => false;
            ProviderPanel.AnimationsEnabled = false;
            var notices = new List<(string Title, string Body)>();
            UsageNotifier.Send = (title, body) => notices.Add((title, body));
            Action<string>? toast = null;
            UsageNotifier.Subscribe = handler => toast = handler;
            var messages = new List<string>();
            TrayApp.ShowMessage = text => messages.Add(text);
            TrayApp.ShowDialog = _ => throw new InvalidOperationException("No dialog expected");

            var reset = DateTimeOffset.Now.AddHours(2);
            var calls = new List<string>();
            var responses = new Dictionary<string, Func<ProviderReading>>
            {
                ["claude"] = () => new([new(MetricWindow.Session, 95, reset), new(MetricWindow.Weekly, 40, reset.AddDays(2))]),
                ["codex"] = () => new([new(MetricWindow.Session, 10, reset)]),
                ["gemini"] = () => new([], new ProviderError(ErrorCode.AntigravityNotInstalled)),
                ["opencode"] = () => new([], new ProviderError(ErrorCode.Limited, RetryAt: DateTimeOffset.Now.AddMinutes(10)),
                    DateTimeOffset.Now.AddMinutes(10)),
                ["ollama"] = () => new([new(MetricWindow.Session, 5, reset)]),
            };
            Task<ProviderReading> Source(ProviderDefinition definition)
            {
                calls.Add(definition.Id);
                return Task.FromResult(responses[definition.Id]());
            }

            // Un archivo corrupto avisa y arranca con los valores por defecto.
            File.WriteAllText(settings, "not json");
            Localization.SetLanguage(AppLanguage.Spanish);
            using (var broken = new TrayApp(settings, cache, Source, runKey))
                Check(messages.Count == 1 && messages[0].Length > 0 && broken.Providers.Count == ProviderSources.All.Length,
                    "Corrupt settings must warn and fall back to the defaults");
            File.Delete(settings);
            messages.Clear();

            // La última lectura guardada se muestra al arrancar.
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new SavedReading("claude", [new(MetricWindow.Session, 33, DateTimeOffset.Now.AddHours(1))], DateTimeOffset.Now.AddMinutes(-3))
            }));
            SettingsStore.Save(new TrayPreferences(SettingsStore.Normalize([]), null, WidgetLayout.SingleRow, null, AppLanguage.Spanish), settings);

            using var app = new TrayApp(settings, cache, Source, runKey);
            Check(app.Providers[0].Reading.Metrics.Single().Percent == 33 && app.Providers[0].UpdatedAt is not null,
                "The cached reading must be restored at startup");
            Check(app.Menu.Items.OfType<ToolStripMenuItem>().Select(item => item.Text)
                .SequenceEqual([Texts.RefreshNow, Texts.SettingsMenu, Texts.Exit]), "The menu must be localized");
            var state = app.CurrentWidgetState();
            Check(state.Providers.Length == 2 && !state.Refreshing && !state.Configuring && !state.Closing && state.Layout == WidgetLayout.SingleRow,
                "The widget state must reflect the visible providers");
            var appToast = toast!;

            // Primera pasada: Start lee todos los proveedores, guarda la caché y avisa una vez.
            app.Start(null, EventArgs.Empty);
            Pump(() => calls.Count >= ProviderSources.All.Length && !app.Refreshing, "the first refresh");
            Check(calls.Distinct().Count() == ProviderSources.All.Length, "Hidden providers are queried too");
            Check(app.Providers.Single(p => p.Definition.Id == "claude").Reading.Metrics[0].Percent == 95
                && app.Providers.Single(p => p.Definition.Id == "gemini").Reading.Error is not null,
                "Readings and errors must be stored per provider");
            Check(app.Widget.Visible, "The widget must be shown after starting");
            Check(File.Exists(cache) && File.ReadAllText(cache).Contains("\"claude\"") && !File.ReadAllText(cache).Contains("gemini"),
                "Only providers with a valid reading are cached");
            Check(notices.Count == 1 && notices[0].Title.Contains("Claude") && notices[0].Body.Contains("95%"),
                "A limit over the threshold must raise one notice");
            var claudeState = app.Providers.Single(p => p.Definition.Id == "claude");

            // Una pasada no vencida no consulta; una manual solo adelanta los visibles.
            calls.Clear();
            app.RefreshAllAsync(manual: false).Wait();
            Check(calls.Count == 0, "Nothing is due right after a refresh");
            app.RefreshAllAsync(manual: true).Wait();
            Pump(() => !app.Refreshing, "the manual refresh");
            Check(calls.Distinct().OrderBy(id => id).SequenceEqual(["claude", "codex"]),
                "A manual refresh must only bring forward the visible providers");
            Check(notices.Count == 1, "The same limit must not notify twice");

            // Error de un proveedor con lectura previa: conserva las métricas y marca el error.
            responses["claude"] = () => new([], new ProviderError(ErrorCode.NoConnection));
            app.RefreshAllAsync().Wait();
            Check(claudeState.Reading.Metrics.Count == 2 && claudeState.Reading.Error?.Code == ErrorCode.NoConnection,
                "A failed refresh must keep the last metrics and report the error");
            responses["claude"] = () => new([new(MetricWindow.Session, 20, reset)]);

            // Una pasada manual con otra en curso se repite al terminar la primera.
            var gate = new TaskCompletionSource<ProviderReading>();
            int gated = 0;
            Task<ProviderReading> GatedSource(ProviderDefinition definition)
            {
                calls.Add(definition.Id);
                return Interlocked.Increment(ref gated) == 1 ? gate.Task : Task.FromResult(responses[definition.Id]());
            }
            using var gatedApp = new TrayApp(settings, cache, GatedSource, runKey);
            calls.Clear();
            var first = gatedApp.RefreshAllAsync();
            Check(gatedApp.Refreshing && gatedApp.CurrentWidgetState().Refreshing, "A refresh in progress must be reported");
            gatedApp.RefreshAllAsync(manual: true).Wait();
            gatedApp.RefreshAllAsync(manual: false).Wait();
            gate.SetResult(new([new(MetricWindow.Session, 1)]));
            Pump(() => first.IsCompleted && !gatedApp.Refreshing && calls.Count >= 6, "the repeated refresh");
            Check(calls.Count >= 6, "A manual request during a refresh must trigger another one");

            // Se cierra mientras se lee: el resultado tardío se descarta.
            var lateGate = new TaskCompletionSource<ProviderReading>();
            var late = new TrayApp(settings, cache, _ => lateGate.Task, runKey);
            var lateToast = toast!;
            var pending = late.RefreshAllAsync();
            late.Dispose();
            lateGate.SetResult(new([new(MetricWindow.Session, 99)]));
            Pump(() => pending.IsCompleted, "the late refresh");
            Check(late.Providers.All(p => p.Reading.Metrics.Count == 0 || p.Reading.Metrics[0].Percent != 99),
                "A result arriving after closing must be discarded");
            late.RefreshAllAsync().Wait();
            late.Dispose();
            late.TogglePanel();
            late.OpenFromNotification();
            Task.Run(() => lateToast("action=open")).Wait();
            Check(!late.Panel.Visible, "A closed app must ignore panel requests");

            // Ratón sobre el widget: clic izquierdo abre y cierra el panel, derecho el menú, doble clic refresca.
            var widget = app.Widget;
            void Mouse(string method, MouseButtons button) =>
                typeof(Control).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(widget, [new MouseEventArgs(button, method == "OnMouseDoubleClick" ? 2 : 1, 5, 5, 0)]);
            Mouse("OnMouseClick", MouseButtons.Left);
            Check(app.Panel.Visible, "A left click must open the panel");
            Mouse("OnMouseClick", MouseButtons.Left);
            app.Panel.Dismiss();
            Mouse("OnMouseClick", MouseButtons.Middle);
            Mouse("OnMouseClick", MouseButtons.Right);
            Check(app.Menu.Visible, "A right click must show the context menu");
            app.Menu.Close();
            calls.Clear();
            Mouse("OnMouseDoubleClick", MouseButtons.Left);
            Mouse("OnMouseDoubleClick", MouseButtons.Right);
            Pump(() => calls.Count >= 2 && !app.Refreshing, "the double click refresh");
            Check(!app.Panel.Visible, "A double click must dismiss the panel and refresh");

            // Icono de la bandeja.
            Call(app, "OnNotificationClick", null, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
            Check(app.Panel.Visible, "A left click on the tray icon must open the panel");
            app.Panel.Dismiss();
            Call(app, "OnNotificationClick", null, new MouseEventArgs(MouseButtons.Right, 1, 0, 0, 0));
            Check(!app.Panel.Visible, "Other buttons on the tray icon must not open the panel");

            // Clic en la notificación: abre el panel desde otro hilo; otros argumentos o un cierre se ignoran.
            Task.Run(() => appToast("action=open")).Wait();
            Pump(() => app.Panel.Visible, "the toast activation");
            app.Panel.Dismiss();
            Task.Run(() => appToast("action=none")).Wait();
            app.Widget.Hide();
            app.TogglePanel();
            Check(app.Panel.Visible, "Without a visible widget the panel opens at the cursor");
            app.Panel.Dismiss();

            // Menú: actualizar, configuración (fuera del bucle del menú) y salir.
            var items = app.Menu.Items.OfType<ToolStripMenuItem>().ToArray();
            calls.Clear();
            items[0].PerformClick();
            Pump(() => calls.Count >= 2 && !app.Refreshing, "the menu refresh");
            var opened = new List<ConfigurationForm>();
            TrayApp.ShowDialog = form => { opened.Add((ConfigurationForm)form); return DialogResult.Cancel; };
            items[1].PerformClick();
            Pump(() => opened.Count == 1, "the settings menu");
            Call(app, "OnNotificationDoubleClick", null, EventArgs.Empty);
            Check(opened.Count == 2, "Double clicking the tray icon must open the settings");
            bool exited = false;
            app.ThreadExit += (_, _) => exited = true;
            items[2].PerformClick();
            Check(exited, "Exit must end the application context");

            // Temporizador del widget: recrea el widget descartado.
            var oldWidget = app.Widget;
            oldWidget.Dispose();
            app.OnWidgetTick(null, EventArgs.Empty);
            Check(!ReferenceEquals(oldWidget, app.Widget) && !app.Widget.IsDisposed, "A disposed widget must be recreated by the timer");
            app.OnWidgetTick(null, EventArgs.Empty);

            // Idioma: cambia los textos del menú y no hace nada si es el mismo.
            app.ApplyLanguage(AppLanguage.Spanish);
            app.ApplyLanguage(AppLanguage.English);
            Check(app.Menu.Items.OfType<ToolStripMenuItem>().First().Text == Texts.RefreshNow && Localization.Language == AppLanguage.English,
                "Changing the language must relocalize the menu");
            app.ApplyLanguage(AppLanguage.Spanish);

            // Icono de bandeja visible solo si no hay proveedores mostrados.
            foreach (var provider in app.Providers) provider.Preference.Enabled = false;
            app.UpdateDisplay();
            Check(app.Notification.Visible, "Without visible providers the tray icon must show");
            foreach (var provider in app.Providers.Take(2)) provider.Preference.Enabled = true;
            app.UpdateDisplay();
            Check(!app.Notification.Visible, "With visible providers the tray icon must hide");

            ConfigurationChecks(app, settings, runKey, messages, v => TrayApp.ShowDialog = v);
        }
        finally
        {
            UsageWidget.ReadTaskbar = readTaskbar;
            UsageWidget.FindFullscreen = findFullscreen;
            UsageWidget.NotifyArea = notifyArea;
            UsageWidget.IsDarkTaskbar = isDarkTaskbar;
            UsageWidget.Animations = animations;
            UsageNotifier.Send = send;
            UsageNotifier.Subscribe = subscribe;
            TrayApp.ShowMessage = message;
            TrayApp.ShowDialog = dialog;
            ProviderPanel.AnimationsEnabled = panelAnimations;
            Localization.SetLanguage(language);
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    // Diálogo de configuración, guardado y clave de inicio con Windows (todo contra rutas y claves de prueba).
    private static void ConfigurationChecks(TrayApp app, string settings, string runKey, List<string> messages,
        Action<Func<Form, DialogResult>> setDialog)
    {
        // Edita el formulario sin mostrarlo al usuario y pulsa el botón indicado.
        Func<Form, DialogResult> Editor(Action<Control[]> edit, string button) => form =>
        {
            form.Opacity = 0;
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();
            var controls = Descendants(form).ToArray();
            edit(controls);
            controls.OfType<Button>().Single(b => b.Text == button).PerformClick();
            Application.DoEvents();
            return form.DialogResult;
        };

        // Configurando se ignoran avisos, panel y notificaciones.
        bool reentered = false;
        setDialog(form =>
        {
            var configuring = app.Configuring;
            app.OpenConfiguration();
            app.OpenFromNotification();
            app.TogglePanel();
            app.ShowAlerts();
            reentered = configuring && app.CurrentWidgetState().Configuring && !app.Panel.Visible;
            return DialogResult.Cancel;
        });
        app.OpenConfiguration();
        Check(reentered && !app.Configuring, "Opening the settings twice must be ignored while the dialog is open");

        // Cancelar no cambia nada.
        setDialog(Editor(_ => { }, Texts.Cancel));
        app.OpenConfiguration();
        Check(!File.Exists(settings) || SettingsStore.Load(settings).Layout == WidgetLayout.SingleRow, "Cancel must not apply anything");

        // Guardar con tema, distribución, idioma y arranque cambiados.
        Check(Registry.CurrentUser.OpenSubKey(runKey) is null, "The test startup key must not exist yet");
        setDialog(Editor(controls =>
        {
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == Texts.Theme).SelectedIndex = 2;
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == Texts.WidgetLayout).SelectedIndex = 1;
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == Texts.Language).SelectedIndex = 1;
            controls.OfType<CheckBox>().Single(c => c.Text == Texts.StartWithWindows).Checked = true;
            var list = controls.OfType<ListView>().Single();
            list.Items[0].Checked = false;
        }, Texts.Save));
        app.OpenConfiguration();
        var saved = SettingsStore.Load(settings);
        Check(saved.DarkMode == true && saved.Layout == WidgetLayout.TwoRows && saved.Language == AppLanguage.English
            && !saved.Providers[0].Enabled, "Saving must persist the chosen options");
        using (var key = Registry.CurrentUser.OpenSubKey(runKey))
            Check(key?.GetValue("UsageTray") is string command && command.StartsWith('"'), "Starting with Windows must write the startup entry");
        Check(app.CurrentWidgetState().Layout == WidgetLayout.TwoRows && app.CurrentWidgetState().DarkMode == true
            && Localization.Language == AppLanguage.English, "Applying the preferences must update the running app");
        Check(app.Providers.Single(p => p.Definition.Id == saved.Providers[0].Id).Preference.Enabled == false, "A provider can be hidden");

        // Guardar sin tocar el arranque solo escribe los ajustes; el estado actual se lee de la clave.
        setDialog(Editor(controls =>
        {
            Check(controls.OfType<CheckBox>().Single(c => c.Text == Texts.StartWithWindows).Checked,
                "The dialog must start with the current startup state");
            controls.OfType<ComboBox>().Single(c => c.AccessibleName == Texts.Theme).SelectedIndex = 0;
        }, Texts.Save));
        app.OpenConfiguration();
        Check(SettingsStore.Load(settings).DarkMode is null, "Saving again must update the settings");

        // Quitar el arranque borra la entrada.
        setDialog(Editor(controls => controls.OfType<CheckBox>().Single(c => c.Text == Texts.StartWithWindows).Checked = false, Texts.Save));
        app.OpenConfiguration();
        using (var key = Registry.CurrentUser.OpenSubKey(runKey))
            Check(key?.GetValue("UsageTray") is null, "Disabling startup must remove the entry");

        // SaveConfiguration: si no se pueden guardar los ajustes se deshace el cambio de arranque.
        var preferences = SettingsStore.Load(settings);
        using (var key = Registry.CurrentUser.CreateSubKey(runKey)) key.SetValue("UsageTray", "\"old.exe\"");
        string blocked = Path.Combine(Path.GetDirectoryName(settings)!, "blocked");
        Directory.CreateDirectory(blocked);
        var blockedApp = new TrayApp(blocked, null, _ => Task.FromResult(new ProviderReading([])), runKey);
        try
        {
            bool failed = false;
            try { blockedApp.SaveConfiguration(preferences, previousStartup: true, startup: false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
            using (var key = Registry.CurrentUser.OpenSubKey(runKey))
                Check(failed && key?.GetValue("UsageTray") as string == "\"old.exe\"", "A failed save must restore the previous startup entry");
            using (var key = Registry.CurrentUser.CreateSubKey(runKey)) key.DeleteValue("UsageTray", false);
            failed = false;
            try { blockedApp.SaveConfiguration(preferences, previousStartup: false, startup: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
            using (var key = Registry.CurrentUser.OpenSubKey(runKey))
                Check(failed && key?.GetValue("UsageTray") is null, "A failed save must remove an entry that did not exist");
        }
        finally { blockedApp.Dispose(); }

        // Un error del sistema al abrir la configuración se avisa y se libera el estado.
        messages.Clear();
        setDialog(_ => throw new UnauthorizedAccessException());
        app.OpenConfiguration();
        Check(messages.SequenceEqual([Texts.StartupSettingsFailed]) && !app.Configuring, "System errors in the settings must be reported");
    }
}
