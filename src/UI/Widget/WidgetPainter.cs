using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace UsageTray;

// Dibujo del contenido del widget sobre el lienzo que prepara LayeredWindow.
internal static class WidgetPainter
{
    public static void Paint(Graphics graphics, Size size, WidgetGeometry geometry, ProviderState[] providers,
        IReadOnlyDictionary<string, Image> logos, bool dark, bool needsBackground, bool hover, double hoverLevel,
        bool refreshing)
    {
        using var alignment = StringFormat.GenericTypographic;
        using var tagAlignment = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        alignment.Alignment = StringAlignment.Far;
        alignment.LineAlignment = StringAlignment.Center;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        PaintBackground(graphics, size, geometry, dark, needsBackground, hover, hoverLevel);

        int rows = Math.Min(geometry.RowsPerBlock, providers.Length);
        int blockLeft = geometry.Scale(8);
        int blockGap = geometry.Scale(18);
        for (int b = 0; b < geometry.BlockColumnWidths.Length; b++)
        {
            int first = b * geometry.RowsPerBlock;
            int rowsInBlock = Math.Min(rows, providers.Length - first);
            for (int r = 0; r < rowsInBlock; r++)
            {
                int top = r * size.Height / rows;
                int bottom = (r + 1) * size.Height / rows;
                PaintRow(graphics, geometry, providers[first + r], logos, dark, refreshing, alignment, tagAlignment,
                    geometry.BlockColumnWidths[b], geometry.BlockTagWidths[b], blockLeft, top, bottom - top);
            }
            blockLeft += geometry.BlockWidth(b) + blockGap;
        }
    }

    private static void PaintBackground(Graphics graphics, Size size, WidgetGeometry geometry, bool dark,
        bool needsBackground, bool hover, double hoverLevel)
    {
        bool showBorder = hover && !needsBackground;
        if (hoverLevel > 0 || showBorder || needsBackground)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            // Bordes alineados a píxel: sin esto el lado izquierdo y el inferior salen a media intensidad.
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            // Radio de 5 px lógicos, medido sobre el resaltado de los iconos de la barra; sin redondear
            // al píxel para que a 125 % quede en 6,25 px como en Windows. El fondo forzado conserva el suyo.
            float diameter = Math.Max(1f, Math.Min((needsBackground ? 12 : 10) * geometry.Dpi / 96f, Math.Min(size.Width, size.Height)));
            if (needsBackground)
            {
                using var outline = RoundedPath(new RectangleF(0, 0, size.Width, size.Height), diameter);
                using var solid = new SolidBrush(dark ? Color.FromArgb(32, 32, 32) : Color.WhiteSmoke);
                graphics.FillPath(solid, outline);
            }
            else
            {
                // Como el resaltado de los iconos de Windows 11 (medido fotograma a fotograma en tema
                // oscuro): un contorno de 1 px que aparece y desaparece de golpe con el cursor, y un relleno
                // interior que se funde. Contorno del mismo tono que el relleno final (blanco ~6 %) salvo la
                // línea superior, más clara (~10 %), que pasa al tono de los lados al bajar por las esquinas.
                var inner = new RectangleF(1, 1, size.Width - 2, size.Height - 2);
                Color side = dark ? Color.FromArgb(15, Color.White) : Color.FromArgb(10, Color.Black);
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
                        Colors = [dark ? Color.FromArgb(26, Color.White) : Color.FromArgb(60, Color.White),
                            dark ? Color.FromArgb(26, Color.White) : Color.FromArgb(60, Color.White), side, side],
                        Positions = [0f, 1f / size.Height, Math.Min(0.99f, diameter / 2 / size.Height), 1f],
                    };
                    graphics.FillPath(ringBrush, ring);
                }
                if (hoverLevel > 0)
                {
                    using var interior = RoundedPath(inner, Math.Max(1f, diameter - 2));
                    using var fill = new SolidBrush(Color.FromArgb((int)Math.Round(side.A * hoverLevel), side));
                    graphics.FillPath(fill, interior);
                }
            }
            graphics.PixelOffsetMode = PixelOffsetMode.Default;
        }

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

    private static void PaintRow(Graphics graphics, WidgetGeometry geometry, ProviderState provider,
        IReadOnlyDictionary<string, Image> logos, bool dark, bool refreshing, StringFormat alignment,
        StringFormat tagAlignment, int[] cols, int[] tags, int left, int top, int height)
    {
        logos.TryGetValue($"{provider.Definition.IconPrefix}-{(dark ? "dark" : "light")}", out var logo);
        int logoSize = geometry.LogoSize;
        int innerGap = geometry.Scale(6);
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
            using var labelFont = new Font("Segoe UI", geometry.Scale(11), FontStyle.Bold, GraphicsUnit.Pixel);
            using var labelBrush = new SolidBrush(dark ? Color.WhiteSmoke : Color.FromArgb(28, 28, 28));
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString(provider.Definition.Initials, labelFont, labelBrush,
                new RectangleF(left - geometry.Scale(2), top, logoSize + geometry.Scale(4), height), center);
        }

        var muted = dark ? Color.Silver : Color.DimGray;
        float x = left + logoSize + innerGap;
        if (WidgetGeometry.HasNoReading(provider))
        {
            DrawText(graphics, geometry, "!", geometry.NumberFont, new RectangleF(x, top, cols[0], height), alignment,
                muted, dark, refreshing);
            return;
        }

        int metricCount = Math.Min(WidgetGeometry.MetricCount(provider), cols.Length);
        for (int i = 0; i < metricCount; i++)
        {
            var metric = WidgetGeometry.VisibleMetric(provider, i);
            var color = provider.Reading.Error is not null ? muted
                : metric?.Percent is { } percent ? UsageColor(percent, dark)
                : dark ? Color.WhiteSmoke : Color.FromArgb(28, 28, 28);
            var column = new RectangleF(x, top, cols[i], height);
            DrawText(graphics, geometry, metric?.Text ?? "--", geometry.NumberFont, column, alignment, color, dark, refreshing);
            string tag = Texts.WindowTag(metric?.Window);
            if (tag.Length > 0)
                DrawText(graphics, geometry, tag, geometry.TagFont, new RectangleF(column.Right + geometry.Scale(1), top + geometry.Scale(1),
                    tags[i] + geometry.Scale(2), height), tagAlignment, muted, dark, refreshing);
            x += geometry.MetricColumnWidth(cols[i], tags[i]) + innerGap;
        }
    }

    // Sombra común del número y de su etiqueta: 1 px desplazada, más tenue mientras se refresca.
    private static void DrawText(Graphics graphics, WidgetGeometry geometry, string text, Font font, RectangleF rect,
        StringFormat format, Color color, bool dark, bool refreshing)
    {
        var shadow = rect;
        shadow.Offset(0, geometry.Scale(1));
        using var shade = new SolidBrush(Color.FromArgb(refreshing ? 77 : 153,
            dark ? Color.Black : Color.White));
        using var brush = new SolidBrush(color);
        graphics.DrawString(text, font, shade, shadow, format);
        graphics.DrawString(text, font, brush, rect, format);
    }

    private static Color UsageColor(double percent, bool dark) => percent switch
    {
        >= 90 => dark ? Color.LightCoral : Color.Firebrick,
        >= 75 => dark ? Color.Gold : Color.SaddleBrown,
        _ => dark ? Color.LightGreen : Color.DarkGreen,
    };
}
