using System.Reflection;
using System.Runtime.InteropServices;
using UsageTray;

// Pruebas del panel emergente: medidas, dibujo en Bitmap, desplazamiento, ratón, teclado, tema y animaciones.
internal static class PanelTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    private static object? Call(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, Any)!.Invoke(target, args);

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, Any)!.GetValue(target)!;

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, Any)!.SetValue(target, value);

    private static ProviderState State(string id, string name, ProviderReading reading) =>
        new(new ProviderDefinition(id, name, name[..1]), new ProviderPreference { Id = id, Enabled = true }) { Reading = reading };

    private static Bitmap Paint(ProviderPanel panel)
    {
        var image = new Bitmap(panel.Width, panel.Height);
        using var g = Graphics.FromImage(image);
        Call(panel, "OnPaint", new PaintEventArgs(g, new Rectangle(Point.Empty, image.Size)));
        return image;
    }

    private static bool Has(Bitmap image, Color color)
    {
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y).ToArgb() == color.ToArgb()) return true;
        return false;
    }

    private static bool Differs(Bitmap a, Bitmap b)
    {
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) return true;
        return false;
    }

    private static void Key(ProviderPanel panel, Keys keys, bool handled = true)
    {
        var message = new Message();
        object?[] args = [message, keys];
        Check((bool)Call(panel, "ProcessCmdKey", args)! == handled, $"Key {keys} handled flag");
    }

    private static void Mouse(ProviderPanel panel, string handler, MouseButtons button, Point point, int delta = 0) =>
        Call(panel, handler, new MouseEventArgs(button, 1, point.X, point.Y, delta));

    public static void Run()
    {
        Exception? failure = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var thread = new Thread(() =>
        {
            try { RunSta(); }
            catch (Exception error) { failure = error; }
        }) { Name = "PanelTests" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Exception("PanelTests: " + failure.Message, failure);
        Console.WriteLine($"OK: panel (layout, painting, scrolling, mouse, keyboard, theme and animation) in {clock.Elapsed.TotalSeconds:0.0} s.");
    }

    private static void RunSta()
    {
        bool animations = ProviderPanel.AnimationsEnabled;
        try
        {
            ProviderPanel.AnimationsEnabled = false;
            Content();
            Painting();
            Scrolling();
            Interaction();
            Window();
            Animated();
        }
        finally { ProviderPanel.AnimationsEnabled = animations; }
    }

    private static Rectangle Anchor()
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        return new Rectangle(area.Right - 320, area.Bottom - 48, 300, 48);
    }

    private static ProviderState[] Many()
    {
        var now = DateTimeOffset.Now;
        return
        [
            State("claude", "Claude", new([new(MetricWindow.Session, 30, now.AddHours(2)),
                new(MetricWindow.Weekly, 80, now.AddDays(2)), new(MetricWindow.Monthly, 95, now.AddDays(20))])),
            State("codex", "Codex", new([new(MetricWindow.Session, 0, null), new(MetricWindow.Weekly, 100, now.AddHours(1))])),
            State("gemini", "Antigravity", new([new("gemini-session", null, null), new("gemini-weekly", 74.6, now.AddDays(1))])),
            State("opencode", "OpenCode", new([], new ProviderError(ErrorCode.Unrecognized,
                string.Join(' ', Enumerable.Repeat("Error de conexión", 20))))),
            State("extra", "Extra", new([new(MetricWindow.Session, 50, now.AddHours(3))])),
            State("extra2", "Extra 2", new([new(MetricWindow.Session, 10, now.AddHours(3)),
                new(MetricWindow.Weekly, 90, now.AddHours(3))]))
        ];
    }

    private static void Content()
    {
        var anchor = Anchor();
        using var panel = new ProviderPanel(() => Task.CompletedTask, () => { }, false);
        Check(panel.IsHandleCreated && !panel.Visible && panel.AccessibleName == Texts.PanelAccessibleName,
            "Panel is created hidden with its handle");
        // Sin lecturas ni diseño el dibujo solo rellena el fondo.
        using (var empty = Paint(panel))
            Check(empty.GetPixel(5, 5).R == 249, "Unlaid panel paints only its background");

        var providers = Many();
        panel.UpdateReading(providers, false);
        panel.Prepare(anchor);
        var text = panel.AccessibleDescription!;
        Check(providers.All(p => text.Contains(p.DisplayName)), "All provider names are exposed");
        Check(text.Contains("30%") && text.Contains("95%") && text.Contains("--") && text.Contains("75%"),
            "Metric values (including missing and rounded ones) are exposed");
        Check(text.Contains(providers[3].Reading.Error!.Message), "Errors are exposed");
        Check(text.Contains(Texts.FormatReset(providers[0].Reading.Metrics[0].ResetAt!.Value, DateTimeOffset.Now)),
            "Reset text is exposed");
        Check(panel.Height <= panel.LogicalToDeviceUnits(440) && panel.Height > panel.LogicalToDeviceUnits(100),
            "Tall content is capped to the maximum panel height");

        // Mismo contenido: no se recompone; error con RetryAt: se oculta el error.
        string before = panel.AccessibleDescription!;
        panel.UpdateReading(providers, false);
        Check(panel.AccessibleDescription == before, "Identical content keeps the layout");
        var limited = State("claude", "Claude", new([], new ProviderError(ErrorCode.Limited, "Claude",
            RetryAt: DateTimeOffset.Now.AddMinutes(5)), DateTimeOffset.Now.AddMinutes(5)));
        panel.UpdateReading([limited], false);
        Check(panel.AccessibleDescription!.Contains(Texts.WaitingFirstQuery) && !panel.AccessibleDescription.Contains(limited.Reading.Error!.Message),
            "A rate-limited provider shows waiting text instead of the error");
        panel.UpdateReading([limited, providers[4]], false);
        Check(panel.AccessibleDescription!.Contains("Extra"), "A different provider count recomposes");
        panel.UpdateReading([limited, providers[1]], false);
        Check(panel.AccessibleDescription!.Contains("Codex") && !panel.AccessibleDescription.Contains("Extra"),
            "A different name recomposes");
        providers[1].Reading = new([new(MetricWindow.Session, 55, null)]);
        panel.UpdateReading([limited, providers[1]], false);
        Check(panel.AccessibleDescription!.Contains("55%"), "Different metrics recompose");
        providers[1].Reading = new([new(MetricWindow.Session, 55, null)], new ProviderError(ErrorCode.NoLimits, "Codex"));
        panel.UpdateReading([limited, providers[1]], true);
        Check(panel.AccessibleDescription!.Contains(providers[1].Reading.Error!.Message), "A new error recomposes");
        Check(Field<bool>(panel, "_refreshing"), "Refreshing flag is stored");

        // Idioma y fecha: se recompone el texto; con otro DPI se reescalan fuentes y desplazamiento.
        panel.UpdateReading(providers, false);
        before = panel.AccessibleDescription!;
        panel.Relocalize();
        Check(panel.AccessibleName == Texts.PanelAccessibleName && panel.AccessibleDescription == before,
            "Relocalize rebuilds the same content");
        int width = Field<int>(panel, "_layoutWidth");
        panel.ScrollTo(40);
        Check(panel.ScrollOffset > 0, "There is something to scroll");
        int offset = panel.ScrollOffset;
        int dpi = Field<int>(panel, "_dpi");
        Call(panel, "BuildLayout", width, dpi * 2, DateTimeOffset.Now);
        Check(Field<int>(panel, "_dpi") == dpi * 2 && panel.ScrollOffset == offset * 2, "A DPI change rescales the offset");
        int height = Field<int>(panel, "_contentHeight");
        Call(panel, "BuildLayout", width, dpi, DateTimeOffset.Now.AddDays(2));
        Check(Field<int>(panel, "_dpi") == dpi && Field<int>(panel, "_contentHeight") != height,
            "A new day or DPI rebuilds the layout");
        Call(panel, "BuildLayout", width, dpi, DateTimeOffset.Now.AddDays(2));

        // Ancla vacía (cursor): se usa la pantalla del punto y la altura se ajusta al contenido.
        var area = Screen.PrimaryScreen!.WorkingArea;
        panel.UpdateReading([providers[0]], false);
        panel.Prepare(new Rectangle(area.Right - 1, area.Bottom - 1, 0, 0));
        Check(area.Contains(panel.Bounds) && panel.Height < panel.LogicalToDeviceUnits(440), "Cursor anchor fits in the work area");
        // Un ancla fuera de la pantalla se recoloca dentro del área de trabajo.
        panel.Prepare(new Rectangle(area.Left - 5000, area.Top - 5000, 10, 10));
        Check(Screen.FromRectangle(panel.Bounds).WorkingArea.Contains(panel.Bounds), "Anchor outside the screen is clamped");
        if (Screen.AllScreens.Length > 1)
        {
            var other = Screen.AllScreens.First(s => s.DeviceName != Screen.PrimaryScreen!.DeviceName).WorkingArea;
            panel.Prepare(new Rectangle(other.Right - 50, other.Bottom - 48, 40, 48));
            Check(other.Contains(panel.Bounds), "Panel follows the anchor to another monitor");
        }
        Check(panel.AccessibleDescription is not null, "Description kept");
    }

    private static void Painting()
    {
        foreach (bool dark in new[] { false, true })
        {
            using var panel = new ProviderPanel(() => Task.CompletedTask, () => { }, dark);
            panel.UpdateReading(Many(), false);
            panel.Prepare(Anchor());
            using var image = Paint(panel);
            Check(image.GetPixel(5, 5).R == (dark ? 43 : 249), $"Background in {(dark ? "dark" : "light")} theme");
            Check(Has(image, Color.FromArgb(93, 202, 90)), "Normal bar color");
            panel.ScrollTo(int.MaxValue);
            using var bottom = Paint(panel);
            Check(Has(bottom, Color.FromArgb(239, 176, 39)) || Has(image, Color.FromArgb(239, 176, 39)), "Warning bar color");
            Check(Has(bottom, Color.FromArgb(240, 90, 90)) || Has(image, Color.FromArgb(240, 90, 90)), "Critical bar color");
            Check(Has(image, dark ? Color.FromArgb(76, 76, 76) : Color.FromArgb(224, 224, 224)), "Bar track color");
            Check(Has(image, Color.Gray), "Scroll thumb is drawn when the content overflows");


            // Borde propio cuando DWM no pinta el suyo.
            SetField(panel, "_nativeBorder", false);
            using var bordered = Paint(panel);
            var border = dark ? Color.FromArgb(83, 83, 83) : SystemColors.ControlDark;
            Check(bordered.GetPixel(0, 0).ToArgb() == border.ToArgb(), "Fallback border is painted");

            // Un solo proveedor sin barra desplazadora, sin lecturas y con lecturas sin porcentaje.
            panel.UpdateReading([State("a", "A", new([new(MetricWindow.Session, null, null)]))], false);
            using var small = Paint(panel);
            Check(!Has(small, Color.Gray), "No thumb when the content fits");
            panel.UpdateReading([State("a", "A", new([]))], false);
            using var waiting = Paint(panel);
            Check(waiting.GetPixel(5, 5).R == (dark ? 43 : 249), "Waiting text paints");
            panel.UpdateReading([State("a", "A", new([UsageMetric.Percentage(MetricWindow.Session, 1, null)]))], true);
            using var refreshing = Paint(panel);
            Check(refreshing.GetPixel(5, 5).R == (dark ? 43 : 249) && Has(refreshing, Color.FromArgb(93, 202, 90)), "Refreshing footer paints the content");
        }
    }

    private static void Scrolling()
    {
        using var panel = new ProviderPanel(() => Task.CompletedTask, () => { });
        panel.UpdateReading(Many(), false);
        panel.Prepare(Anchor());
        int line = panel.ScrollLineHeight, page = panel.ScrollPageHeight;
        panel.ScrollWheel(120, 0);
        panel.ScrollWheel(-120, 3);
        Check(panel.ScrollOffset == 3 * line, "Wheel down scrolls by lines");
        panel.ScrollWheel(120, 3);
        panel.ScrollWheel(120, 3);
        Check(panel.ScrollOffset == 0, "Wheel up is clamped at the top");
        panel.ScrollTo(0);
        panel.ScrollWheel(-120, -1);
        Check(panel.ScrollOffset == page, "Page mode scrolls by the viewport height");
        panel.ScrollTo(int.MaxValue);
        int bottom = panel.ScrollOffset;
        panel.ScrollTo(bottom);

        // Rueda por mensaje: dentro y fuera del área cliente.
        int lines = SystemInformation.MouseWheelScrollLines;
        panel.ScrollTo(0);
        Mouse(panel, "OnMouseWheel", MouseButtons.None, new Point(50, 50), -120);
        int expected = lines == 0 ? 0 : lines < 0 ? page : lines * line;
        Check(panel.ScrollOffset == Math.Min(expected, bottom), "Mouse wheel event scrolls");
        panel.ScrollTo(0);
        Mouse(panel, "OnMouseWheel", MouseButtons.None, new Point(-50, -50), -120);
        Check(panel.ScrollOffset == 0, "Wheel outside the client area is ignored");

        // Teclado.
        panel.ScrollTo(0);
        Key(panel, Keys.Down);
        Check(panel.ScrollOffset == line, "Down key");
        Key(panel, Keys.Up);
        Check(panel.ScrollOffset == 0, "Up key");
        Key(panel, Keys.PageDown);
        Check(panel.ScrollOffset == page, "PageDown key");
        Key(panel, Keys.PageUp);
        Check(panel.ScrollOffset == 0, "PageUp key");
        Key(panel, Keys.End);
        Check(panel.ScrollOffset == bottom, "End key");
        Key(panel, Keys.Home);
        Check(panel.ScrollOffset == 0, "Home key");
        Key(panel, Keys.A, handled: false);

        // Barra de desplazamiento: clic fuera del pulgar, arrastre y soltar.
        int x = panel.Width - panel.LogicalToDeviceUnits(8);
        Mouse(panel, "OnMouseDown", MouseButtons.Right, new Point(x, 100));
        Check(panel.ScrollOffset == 0, "Right button is ignored");
        Mouse(panel, "OnMouseDown", MouseButtons.Left, new Point(x, panel.Height - panel.LogicalToDeviceUnits(80)));
        int jumped = panel.ScrollOffset;
        Check(jumped > 0, "Clicking the track jumps towards that position");
        Mouse(panel, "OnMouseMove", MouseButtons.Left, new Point(x, panel.Height - panel.LogicalToDeviceUnits(60)));
        Check(panel.ScrollOffset >= jumped, "Dragging the thumb scrolls");
        using (var dragging = Paint(panel)) Check(Has(dragging, Color.FromArgb(100, 100, 100)) || Has(dragging, Color.FromArgb(174, 174, 174)),
            "Thumb is highlighted while dragging");
        Mouse(panel, "OnMouseUp", MouseButtons.Left, new Point(x, 100));
        int after = panel.ScrollOffset;
        Mouse(panel, "OnMouseMove", MouseButtons.None, new Point(x, 10));
        Check(panel.ScrollOffset == after, "Releasing ends the drag");
        // Clic sobre el propio pulgar: no salta.
        panel.ScrollTo(0);
        var thumb = (Rectangle)typeof(ProviderPanel).GetProperty("Thumb", Any)!.GetValue(panel)!;
        Mouse(panel, "OnMouseDown", MouseButtons.Left, new Point(thumb.X + 1, thumb.Y + thumb.Height / 2));
        Check(panel.ScrollOffset == 0, "Clicking the thumb does not jump");
        Mouse(panel, "OnMouseUp", MouseButtons.Left, new Point(thumb.X + 1, 0));
        // Soltar sin que Windows envíe el cambio de captura también limpia el estado.
        Mouse(panel, "OnMouseDown", MouseButtons.Left, new Point(x, 100));
        panel.Capture = false;
        Call(panel, "OnMouseCaptureChanged", EventArgs.Empty);
        Check(Field<int?>(panel, "_dragOrigin") is null, "Capture loss ends the drag");
        Call(panel, "OnMouseCaptureChanged", EventArgs.Empty);

        // Ocultar reinicia el estado transitorio.
        panel.OpenAt(Anchor());
        panel.ScrollWheel(-60, 3);
        Mouse(panel, "OnMouseDown", MouseButtons.Left, new Point(20, 20));
        panel.Dismiss();
        Check(Field<int>(panel, "_wheelRemainder") == 0 && Field<object>(panel, "_hover").ToString() == "None",
            "Hiding clears wheel remainder and hover");
    }

    private static void Interaction()
    {
        int refreshed = 0, configured = 0;
        bool fail = false;
        using var panel = new ProviderPanel(() => { refreshed++; return fail ? Task.FromException(new IOException()) : Task.CompletedTask; },
            () => configured++, false);
        panel.UpdateReading(Many(), false);
        panel.OpenAt(Anchor());
        int y = panel.Height - panel.LogicalToDeviceUnits(24);
        var refresh = new Point(panel.Width / 4, y);
        var configure = new Point(panel.Width * 3 / 4, y);
        var middle = new Point(panel.Width / 2, y);
        int Shade(Point point)
        {
            using var image = Paint(panel);
            return image.GetPixel(point.X, point.Y).R;
        }
        int Edge(Point point) => Shade(new Point(point.X - panel.LogicalToDeviceUnits(60), point.Y));
        int idle = Edge(configure);

        // Resaltado inmediato (sin animaciones) y su retirada.
        Mouse(panel, "OnMouseMove", MouseButtons.None, configure);
        int hovered = Edge(configure);
        Check(hovered < idle, "Hover shades the button");
        Mouse(panel, "OnMouseMove", MouseButtons.None, new Point(configure.X + 1, configure.Y));
        Check(Cursor(panel) == Cursors.Hand, "Hand cursor over a button");
        Mouse(panel, "OnMouseDown", MouseButtons.Left, configure);
        Check(Edge(configure) < hovered, "Pressed is darker than hover");
        Mouse(panel, "OnMouseUp", MouseButtons.Left, configure);
        Check(configured == 1 && !panel.Visible, "Configure click dismisses and calls the callback");
        panel.OpenAt(Anchor());
        Mouse(panel, "OnMouseMove", MouseButtons.None, middle);
        Check(Cursor(panel) == Cursors.Default && Edge(configure) == idle, "Hover is cleared between buttons");
        Call(panel, "OnMouseLeave", EventArgs.Empty);

        Mouse(panel, "OnMouseDown", MouseButtons.Left, refresh);
        Mouse(panel, "OnMouseUp", MouseButtons.Left, refresh);
        Check(refreshed == 1, "Refresh click calls the callback");
        // Soltar fuera del botón pulsado no ejecuta nada.
        Mouse(panel, "OnMouseDown", MouseButtons.Left, refresh);
        Mouse(panel, "OnMouseUp", MouseButtons.Left, configure);
        Mouse(panel, "OnMouseUp", MouseButtons.Right, configure);
        Check(refreshed == 1 && configured == 1, "Release elsewhere does nothing");
        fail = true;
        Mouse(panel, "OnMouseDown", MouseButtons.Left, refresh);
        Mouse(panel, "OnMouseUp", MouseButtons.Left, refresh);
        Check(refreshed == 2, "A failing refresh is swallowed");

        // Con la actualización en curso el botón queda desactivado.
        panel.UpdateReading(Many(), true);
        Mouse(panel, "OnMouseDown", MouseButtons.Left, refresh);
        Mouse(panel, "OnMouseUp", MouseButtons.Left, refresh);
        Check(refreshed == 2, "Refresh is disabled while refreshing");
        Mouse(panel, "OnMouseMove", MouseButtons.None, refresh);
        Check(Edge(refresh) == Edge(new Point(refresh.X, refresh.Y)) && Cursor(panel) == Cursors.Default,
            "Disabled button does not highlight");
        Key(panel, Keys.Tab);
        Key(panel, Keys.Enter);
        Check(refreshed == 2 && configured == 1 + 1, "Tab skips the disabled refresh and Enter configures");
        panel.OpenAt(Anchor());
        panel.UpdateReading(Many(), false);

        // Teclado: ciclo de Tab, Mayús+Tab, Intro/Espacio y Escape.
        Key(panel, Keys.Enter);
        using var plain = Paint(panel);
        Key(panel, Keys.Tab);
        using (var focused = Paint(panel)) Check(Differs(plain, focused), "Focus rectangle paints on refresh");
        Key(panel, Keys.Space);
        Check(refreshed == 3, "Space activates the focused refresh");
        Key(panel, Keys.Tab);
        using (var focused = Paint(panel)) Check(Differs(plain, focused), "Focus rectangle paints on configure");
        Key(panel, Keys.Tab);
        Key(panel, Keys.Enter);
        Check(refreshed == 4, "Tab cycles back to refresh");
        Key(panel, Keys.Shift | Keys.Tab);
        Key(panel, Keys.Enter);
        Check(configured == 3 && !panel.Visible, "Shift+Tab goes back to configure");
        panel.OpenAt(Anchor());
        Key(panel, Keys.Shift | Keys.Tab);
        Key(panel, Keys.Shift | Keys.Tab);
        Key(panel, Keys.Escape);
        Check(!panel.Visible, "Escape hides the panel");

        // Resaltado con y sin fundido: se avanza el temporizador a mano.
        panel.OpenAt(Anchor());
        ProviderPanel.AnimationsEnabled = true;
        var clock = Field<System.Diagnostics.Stopwatch>(panel, "_hoverClock");
        Mouse(panel, "OnMouseMove", MouseButtons.None, configure);
        clock.Restart();
        Thread.Sleep(30);
        Call(panel, "StepHover");
        Thread.Sleep(150);
        Call(panel, "StepHover");
        Check(Field<double[]>(panel, "_hoverLevel")[2] == 1, "Hover fades in to full");
        Mouse(panel, "OnMouseDown", MouseButtons.Left, configure);
        Mouse(panel, "OnMouseUp", MouseButtons.Left, new Point(0, 0));
        panel.OpenAt(Anchor());
        Mouse(panel, "OnMouseMove", MouseButtons.None, configure);
        clock.Restart();
        Thread.Sleep(30);
        Call(panel, "StepHover");
        Call(panel, "OnMouseLeave", EventArgs.Empty);
        clock.Restart();
        Thread.Sleep(60);
        Call(panel, "StepHover");
        Check(Field<double[]>(panel, "_hoverLevel")[2] < 1, "Hover starts fading out");
        Thread.Sleep(250);
        Call(panel, "StepHover");
        Check(Field<double[]>(panel, "_hoverLevel")[2] == 0, "Hover fades out completely");
        var end = DateTime.Now.AddMilliseconds(120);
        while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(5); }
        ProviderPanel.AnimationsEnabled = false;
        panel.Dismiss();
    }

    private static Cursor Cursor(ProviderPanel panel) => panel.Cursor;

    private static void Window()
    {
        using var panel = new ProviderPanel(() => Task.CompletedTask, () => { }, null);
        panel.UpdateReading(Many(), false);
        var anchor = Anchor();
        // Sin ancla no hay posición; DPI cancelado solo cuando hay ancla.
        var dpiArgs = DpiArgs(panel.DeviceDpi);
        Call(panel, "OnDpiChanged", dpiArgs);
        Check(!dpiArgs.Cancel, "DPI change without anchor is not cancelled");
        panel.OpenAt(anchor);
        Check(panel.Visible, "OpenAt shows the panel");
        var bounds = panel.Bounds;
        panel.OpenAt(anchor);
        Check(panel.Visible && panel.Bounds == bounds, "Opening an open panel only activates it");
        dpiArgs = DpiArgs(panel.DeviceDpi);
        Call(panel, "OnDpiChanged", dpiArgs);
        Check(dpiArgs.Cancel && panel.Bounds == bounds, "DPI change with anchor is cancelled and repositioned");

        // Tema del sistema: mensajes de configuración.
        SendMessage(panel.Handle, 0x001A, 0, 0);
        SendMessage(panel.Handle, 0x0014, 0, 0);
        using (var image = Paint(panel))
        {
            using var theme = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            bool dark = theme?.GetValue("AppsUseLightTheme") is 0;
            Check(image.GetPixel(5, 5).R == (dark ? 43 : 249), "System theme message applies the Windows theme");
        }
        panel.SetTheme(true);
        SendMessage(panel.Handle, 0x031A, 0, 0);
        using (var image = Paint(panel)) Check(image.GetPixel(5, 5).R == 43, "Forced dark survives theme messages");
        panel.Dismiss();
        SendMessage(panel.Handle, 0x0015, 0, 0);
        panel.SetTheme(null);

        // Desactivación: se oculta y el primer clic cercano se consume una sola vez.
        panel.OpenAt(anchor);
        Call(panel, "OnDeactivate", EventArgs.Empty);
        Check(!panel.Visible, "Deactivating hides the panel");
        Check(panel.ConsumeDeactivationClick(Cursor_Position()), "A click right after deactivation is consumed");
        Check(!panel.ConsumeDeactivationClick(Cursor_Position()), "Only once");
        panel.OpenAt(anchor);
        Call(panel, "OnDeactivate", EventArgs.Empty);
        Check(!panel.ConsumeDeactivationClick(new Point(Cursor_Position().X + 5000, Cursor_Position().Y)), "Far click is not consumed");
        panel.OpenAt(anchor);
        Call(panel, "OnDeactivate", EventArgs.Empty);
        SetField(panel, "_deactivation", ((Point, long)?)(Cursor_Position(), Environment.TickCount64 - 60_000));
        Check(!panel.ConsumeDeactivationClick(Cursor_Position()), "Old deactivation is not consumed");
        // Desactivar con el panel oculto no hace nada.
        Call(panel, "OnDeactivate", EventArgs.Empty);
        panel.OpenAt(anchor);
        Check(panel.Visible, "Reopening after deactivation works");
        panel.DismissAnimated();
        panel.DismissAnimated();
        Check(!panel.Visible, "DismissAnimated hides instantly without animations");

        // Cierre: del usuario se oculta; de la aplicación se permite.
        panel.OpenAt(anchor);
        panel.Close();
        Check(!panel.Visible && !panel.IsDisposed, "User close keeps the panel reusable");
        var closing = new FormClosingEventArgs(CloseReason.ApplicationExitCall, false);
        Call(panel, "OnFormClosing", closing);
        Check(!closing.Cancel, "Application shutdown is not cancelled");
        panel.Dispose();
        Check(panel.IsDisposed, "Panel disposes");
        using var unused = new ProviderPanel(() => Task.CompletedTask, () => { });
    }

    private static Point Cursor_Position() => System.Windows.Forms.Cursor.Position;

    private static DpiChangedEventArgs DpiArgs(int dpi)
    {
        var rect = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.WriteInt32(rect, 0, 0);
            Marshal.WriteInt32(rect, 4, 0);
            Marshal.WriteInt32(rect, 8, 100);
            Marshal.WriteInt32(rect, 12, 100);
            var message = Message.Create(0, 0x02E0, (nint)(dpi | (dpi << 16)), rect);
            return (DpiChangedEventArgs)Activator.CreateInstance(typeof(DpiChangedEventArgs), Any, null, [dpi, message], null)!;
        }
        finally { Marshal.FreeHGlobal(rect); }
    }

    private static void Animated()
    {
        if (!ProviderPanel.SystemAnimations()) return;
        ProviderPanel.AnimationsEnabled = true;
        using var panel = new ProviderPanel(() => Task.CompletedTask, () => { });
        panel.UpdateReading(Many(), false);
        var anchor = Anchor();
        panel.Prepare(anchor);
        var final = panel.Bounds;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        panel.OpenAt(anchor);
        Check(panel.Visible && panel.Bounds == final, "Opening animation ends at the prepared position");
        Check(timer.ElapsedMilliseconds < 3000, "Opening animation is short");
        panel.DismissAnimated();
        Check(!panel.Visible && panel.Bounds == final, "Closing animation hides and restores the position");
        panel.OpenAt(anchor);
        Call(panel, "OnDeactivate", EventArgs.Empty);
        Check(!panel.Visible, "Deactivation closes with animation");
        ProviderPanel.AnimationsEnabled = false;
    }
}
