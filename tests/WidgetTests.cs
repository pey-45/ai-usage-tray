using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class WidgetTests
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint GwHwndPrev = 3;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;
    private const long WsExAppWindow = 0x40000;
    private static readonly nint HwndTopmost = -1;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern nint GetWindowLongW(nint window, int index);

    private static long GetExStyle(nint window) =>
        (nint.Size == 8 ? GetWindowLongPtrW(window, GwlExStyle) : GetWindowLongW(window, GwlExStyle)).ToInt64();

    private static bool IsWindowAbove(nint window, nint target)
    {
        for (nint current = GetWindow(target, GwHwndPrev); current != 0; current = GetWindow(current, GwHwndPrev))
            if (current == window)
                return true;
        return false;
    }

    public static void Run()
    {
        var type = Assembly.Load("UsageTray").GetType("UsageTray.TrayApp+UsageWidget", throwOnError: true)!;
        var shouldHide = type.GetMethod("ShouldHide", BindingFlags.Instance | BindingFlags.NonPublic)!;
        // Only exercise the visibility state, without creating a window or querying providers.
        var widget = RuntimeHelpers.GetUninitializedObject(type);
        bool Hidden(bool taskbar, nint fullscreen, long time) =>
            (bool)shouldHide.Invoke(widget, [taskbar, fullscreen, time])!;
        static void Check(bool value, string message)
        {
            if (!value) throw new Exception(message);
        }

        Check(!Hidden(false, 0, 0), "Normal windows must leave the widget visible");
        for (int i = 0; i < 100; i++)
            Check(!Hidden(false, 1, i), "A foreground event burst must not confirm fullscreen");
        Check(!Hidden(false, 1, 499), "Fullscreen must persist for the entire interval");
        Check(Hidden(false, 1, 500), "Sustained fullscreen must hide the widget");
        Check(!Hidden(false, 0, 501), "Leaving fullscreen must immediately restore visibility");

        Check(!Hidden(false, 1, 600), "A new fullscreen transition needs confirmation");
        Check(!Hidden(false, 2, 1000), "Switching foreground windows must restart confirmation");
        Check(!Hidden(false, 2, 1499), "Time from another fullscreen window must not count");
        Check(Hidden(false, 2, 1500), "A stable second fullscreen window must hide the widget");
        Check(!Hidden(false, 0, 1501), "Normal activation must clear fullscreen state");

        for (int i = 2000; i < 2100; i++)
            Check(!Hidden(true, 0, i), "Taskbar event bursts must not hide the widget");
        Check(!Hidden(false, 0, 2100), "A transient hidden taskbar must clear its confirmation");
        Check(!Hidden(true, 0, 2200), "A new taskbar transition needs a fresh interval");
        Check(Hidden(true, 0, 2700), "A persistently hidden taskbar must hide the widget");
        Check(!Hidden(false, 0, 2701), "Showing the taskbar must immediately restore visibility");

        Check(!Hidden(true, 0, 3000), "Taskbar transition starts unconfirmed");
        Check(!Hidden(false, 3, 3400), "Taskbar time must not count towards fullscreen confirmation");
        Check(!Hidden(false, 3, 3899), "Different hide reasons must have independent intervals");
        Check(Hidden(false, 3, 3900), "Stable fullscreen must still be confirmed after a taskbar transition");

        var isFullscreenCandidate = type.GetMethod("IsFullscreenCandidate", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool FullscreenCandidate(string className, string? processName) =>
            (bool)isFullscreenCandidate.Invoke(null, [className, processName])!;

        Check(!FullscreenCandidate("ControlCenterWindow", "ShellHost"), "Windows 11 Quick Settings must not count as fullscreen");
        Check(!FullscreenCandidate("ControlCenterWindow", null), "ControlCenterWindow must be excluded by class alone");
        Check(!FullscreenCandidate("Windows.UI.Core.CoreWindow", null), "CoreWindow with unknown process must not count as fullscreen");
        Check(!FullscreenCandidate("Windows.UI.Core.CoreWindow", "ShellHost"), "ShellHost CoreWindow flyouts must not count as fullscreen");
        Check(!FullscreenCandidate("Windows.UI.Core.CoreWindow", "StartMenuExperienceHost"), "Start menu CoreWindow must not count as fullscreen");
        Check(FullscreenCandidate("Windows.UI.Core.CoreWindow", "ScreenClippingHost"), "Snipping Tool capture overlay must count as fullscreen");
        Check(FullscreenCandidate("Windows.UI.Core.CoreWindow", "SnippingTool"), "Windows 11 SnippingTool overlay must count as fullscreen");
        Check(!FullscreenCandidate("SomeFutureFlyoutWindow", "ShellHost"), "ShellHost flyouts must not count as fullscreen");
        Check(!FullscreenCandidate("SomeFutureFlyoutWindow", "ShellExperienceHost"), "ShellExperienceHost flyouts must not count as fullscreen");
        Check(!FullscreenCandidate("SomeFutureFlyoutWindow", "StartMenuExperienceHost"), "Start menu flyouts must not count as fullscreen");
        Check(!FullscreenCandidate("SomeFutureFlyoutWindow", "SearchHost"), "Search flyouts must not count as fullscreen");
        Check(!FullscreenCandidate("SomeFutureFlyoutWindow", "explorer"), "Explorer windows must not count as fullscreen");
        Check(FullscreenCandidate("Chrome_WidgetWin_1", "chrome"), "Fullscreen browser videos must still hide the widget");
        Check(FullscreenCandidate("UnrealWindow", "Game"), "Fullscreen games must still hide the widget");

        var metricTag = type.GetMethod("MetricTag", BindingFlags.Static | BindingFlags.NonPublic)!;
        string Tag(string? window) => (string)metricTag.Invoke(null, [window])!;
        var languageType = type.Assembly.GetType("UsageTray.AppLanguage", throwOnError: true)!;
        var localizationType = type.Assembly.GetType("UsageTray.Localization", throwOnError: true)!;
        var setLanguage = localizationType.GetMethod("SetLanguage",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        void SetAppLanguage(string name) => setLanguage.Invoke(null, [Enum.Parse(languageType, name)]);

        SetAppLanguage("Spanish");
        Check(Tag("session") == "S", "Spanish session metric must map to S");
        Check(Tag("weekly") == "7d", "Spanish weekly metric must avoid W, which reads as Sesión");
        Check(Tag("monthly") == "M", "Spanish monthly metric must map to M");
        SetAppLanguage("English");
        Check(Tag("session") == "S" && Tag("weekly") == "W" && Tag("monthly") == "M",
            "English metric tags must stay S/W/M");
        Check(Tag("Gemini · Sesión") == "", "Localized labels must not be used as metric identities");
        Check(Tag("Presupuesto") == "", "Non-period metrics must not get a period tag");
        Check(Tag(null) == "", "Missing metrics must not get a period tag");

        var isCaptureOverlay = type.GetMethod("IsCaptureOverlay", BindingFlags.Static | BindingFlags.NonPublic)!;
        bool CaptureOverlay(string? processName) => (bool)isCaptureOverlay.Invoke(null, [processName])!;
        Check(CaptureOverlay("SnippingTool"), "SnippingTool must hide the widget immediately");
        Check(CaptureOverlay("ScreenClippingHost"), "ScreenClippingHost must hide the widget immediately");
        Check(!CaptureOverlay("chrome"), "Normal apps must still use the 500 ms fullscreen confirmation");
        Check(!CaptureOverlay(null), "Unknown processes must not trigger immediate hide");

        var coversScreen = type.GetMethod("CoversScreen", BindingFlags.Static | BindingFlags.NonPublic)!;
        var primary = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        bool Covers(int l, int t, int r, int b) => (bool)coversScreen.Invoke(null, [l, t, r, b, primary])!;
        Check(Covers(0, 0, 1920, 1080), "Exact primary screen bounds must count as covering the screen");
        Check(Covers(-1920, 0, 3840, 1080), "Multi-monitor capture overlays must count as covering the screen");
        Check(!Covers(0, 0, 1920, 1032), "Normal windows stopping at the taskbar must not count as covering the screen");

        // Real Win32 Z-order test: when a topmost taskbar window is raised, an owned widget stays above it atomically,
        // and EnsureAboveTaskbar must never jump the widget above a topmost overlay (such as a screenshot capture window).
        var ensureAboveTaskbar = type.GetMethod("EnsureAboveTaskbar", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var fakeTaskbar = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, Size = new(200, 40) };
        using var fakeWidget = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, Size = new(100, 30) };
        using var fakeOverlay = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true, Size = new(300, 200) };
        fakeTaskbar.Show();
        fakeWidget.Show();
        ensureAboveTaskbar.Invoke(null, [fakeWidget.Handle, fakeTaskbar.Handle]);
        Check(IsWindowAbove(fakeWidget.Handle, fakeTaskbar.Handle), "Widget must start above the taskbar");

        SetWindowPos(fakeTaskbar.Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize);
        Check(IsWindowAbove(fakeWidget.Handle, fakeTaskbar.Handle), "Owned widget must remain above the taskbar when taskbar is raised");

        fakeOverlay.Show();
        SetWindowPos(fakeOverlay.Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        Check(IsWindowAbove(fakeOverlay.Handle, fakeWidget.Handle), "Overlay must start above the widget");
        ensureAboveTaskbar.Invoke(null, [fakeWidget.Handle, fakeTaskbar.Handle]);
        Check(IsWindowAbove(fakeWidget.Handle, fakeTaskbar.Handle), "Widget must remain above the taskbar when an overlay is open");
        Check(IsWindowAbove(fakeOverlay.Handle, fakeWidget.Handle), "Widget must not jump above a topmost screenshot overlay");

        // Context menu shown from the owned widget must carry WS_EX_TOOLWINDOW so Windows never adds a taskbar button for it.
        var menuType = Assembly.Load("UsageTray").GetType("UsageTray.TrayApp+TrayContextMenu", throwOnError: true)!;
        using var menu = (ContextMenuStrip)Activator.CreateInstance(menuType, nonPublic: true)!;
        menu.Items.Add("Test");
        menu.Show(fakeWidget, new System.Drawing.Point(0, 0));
        long menuExStyle = GetExStyle(menu.Handle);
        menu.Close();
        Check((menuExStyle & WsExToolWindow) != 0, "Context menu must have WS_EX_TOOLWINDOW to avoid appearing in the taskbar");
        Check((menuExStyle & WsExAppWindow) == 0, "Context menu must not have WS_EX_APPWINDOW");

        Console.WriteLine("OK: widget visibility, shell flyout exclusions, Win32 owner Z-order and context menu taskbar exclusion.");
    }
}
