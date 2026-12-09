using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace UsageTray;

// Presenta el dibujo en una ventana por capas (UpdateLayeredWindow) a través de un DIB.
internal static partial class LayeredWindow
{
    private const uint UlwAlpha = 2;
    private const byte AcSrcAlpha = 1;

    public static bool Present(nint handle, Rectangle bounds, Action<Graphics> paint)
    {
        var location = bounds.Location;
        var size = bounds.Size;
        nint dc = CreateCompatibleDC(0);
        if (dc == 0)
            return false;

        nint dib = 0;
        nint previous = 0;
        try
        {
            var header = new BitmapInfoHeader { Size = 40, Width = size.Width, Height = -size.Height,
                Planes = 1, BitCount = 32 };
            dib = CreateDIBSection(dc, in header, 0, out nint pixels, 0, 0);
            if (dib == 0 || (previous = SelectObject(dc, dib)) == 0)
                return false;

            // GDI+ pinta directamente en el DIB con el alfa premultiplicado que requiere Win32.
            using (var bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, pixels))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.FromArgb(1, Color.Black));
                paint(graphics);
            }

            var source = new PixelPoint();
            var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = AcSrcAlpha };
            var destination = new PixelPoint { X = location.X, Y = location.Y };
            var extent = new PixelSize { Width = size.Width, Height = size.Height };
            return UpdateLayeredWindow(handle, 0, in destination, in extent, dc, in source, 0, in blend, UlwAlpha);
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
    private struct PixelPoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelSize
    {
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint window, nint destinationDc, in PixelPoint destination,
        in PixelSize size, nint sourceDc, in PixelPoint source, uint colorKey, in BlendFunction blend, uint flags);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, in BitmapInfoHeader header, uint usage,
        out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint gdiObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint gdiObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);
}
