using System.Runtime.InteropServices;
using Microsoft.Win32;
using static UsageTray.NativeMethods;

namespace UsageTray;

// Barra de tareas y otras ventanas: pantalla completa, tema y orden Z del widget.
internal static partial class TaskbarWatcher
{
    private const int GwlpHwndParent = -8;
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const uint GwHwndPrev = 3;
    private const uint GwOwner = 4;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint DwmwaCloaked = 14;
    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    // Identificador del proceso propio; las pruebas lo cambian para tratar sus ventanas como ajenas.
    internal static int CurrentProcessId = Environment.ProcessId;

    internal static TaskbarInfo Read(Screen screen) => Read(screen.Bounds, FindWindow("Shell_TrayWnd", null));

    internal static TaskbarInfo Read(Rectangle screen, nint tray)
    {
        var bounds = new WindowRect();
        bool exists = tray != 0 && GetWindowRect(tray, out bounds);
        bool hidden = exists && bounds.Top >= screen.Bottom - 2;
        return new TaskbarInfo(tray, bounds, exists, hidden);
    }

    internal static (nint Window, bool Immediate) FindFullscreenWindow(nint tray, nint foreground, Rectangle screen, bool taskbarHidden)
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
        if (pid == CurrentProcessId
            || (DwmGetWindowAttribute(window, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
            return false;

        Span<ushort> name = stackalloc ushort[256];
        int length = GetClassNameW(window, ref MemoryMarshal.GetReference(name), name.Length);
        string className = new(MemoryMarshal.Cast<ushort, char>(name)[..Math.Max(length, 0)]);

        string? processName = GetProcessName(pid);
        if (!IsFullscreenCandidate(className, processName))
            return false;

        immediate = IsCaptureOverlay(processName);
        return true;
    }

    internal static bool IsCaptureOverlay(string? processName) =>
        processName is not null && (
            processName.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase)
            || processName.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase));

    private static long GetExStyle(nint window) =>
        GetWindowLongPtrW(window, GwlExStyle).ToInt64();

    internal static bool CoversScreen(int left, int top, int right, int bottom, Rectangle screen) =>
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

    internal static bool IsFullscreenCandidate(string className, string? processName)
    {
        if (IsShellOnlyClass(className))
            return false;

        if (string.IsNullOrEmpty(processName))
            return className != "Windows.UI.Core.CoreWindow";

        return !ShellProcesses.Contains(processName);
    }

    internal static string? GetProcessName(uint pid)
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

    private static bool IsWindowAbove(nint window, nint target)
    {
        for (nint current = GetWindow(target, GwHwndPrev); current != 0; current = GetWindow(current, GwHwndPrev))
            if (current == window)
                return true;
        return false;
    }

    internal static void EnsureAboveTaskbar(nint window, nint tray)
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

    private static nint SetOwnerWindow(nint window, nint owner) =>
        SetWindowLongPtrW(window, GwlpHwndParent, owner);

    internal static bool IsDarkTaskbarTheme(string themeKey = ThemeKey)
    {
        using var theme = Registry.CurrentUser.OpenSubKey(themeKey);
        return (theme?.GetValue("SystemUsesLightTheme") ?? theme?.GetValue("AppsUseLightTheme")) is 0;
    }

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string className, string? windowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsZoomed(nint window);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static partial int GetClassNameW(nint window, ref ushort name, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtrW(nint window, int index, nint newValue);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtrW(nint window, int index);
}

// Barra de tareas del sistema: ventana, rectángulo y si está autooculta.
internal readonly record struct TaskbarInfo(nint Tray, WindowRect Bounds, bool Exists, bool Hidden);
