using System.Runtime.InteropServices;

namespace UsageTray;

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
