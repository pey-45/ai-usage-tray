using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace UsageTray;

// Presenta el dibujo en una ventana por capas (UpdateLayeredWindow) a través de un DIB.
internal static class LayeredWindow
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

            var source = Point.Empty;
            var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = AcSrcAlpha };
            return UpdateLayeredWindow(handle, 0, in location, in size, dc, in source, 0, in blend, UlwAlpha);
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
    private struct BlendFunction
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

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
}
