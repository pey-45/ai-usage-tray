using System.Runtime.InteropServices;

namespace UsageTray;

// P/Invoke y constantes compartidos por el panel y el widget.
internal static partial class NativeMethods
{
    internal const uint SwpNoSize = 0x0001, SwpNoMove = 0x0002, SwpNoActivate = 0x0010;
    internal static readonly nint HwndTopmost = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint FindWindowEx(nint parent, nint after, string className, string? windowName);

    // Win32 writes a RECT (left, top, right, bottom) into the four integer fields.
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(nint window, out WindowRect rect);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmFlush();
}
