using System.Drawing.Text;

namespace UsageTray;

// Medidas del widget (fuentes, logo y columnas) para el tamaño y DPI actuales.
internal sealed class WidgetGeometry : IDisposable
{
    private WidgetGeometry(int dpi, int height, int rowsPerBlock, int logoSize, Font numberFont, Font tagFont,
        int[][] blockColumnWidths, int[][] blockTagWidths)
    {
        Dpi = dpi;
        Height = height;
        RowsPerBlock = rowsPerBlock;
        LogoSize = logoSize;
        NumberFont = numberFont;
        TagFont = tagFont;
        BlockColumnWidths = blockColumnWidths;
        BlockTagWidths = blockTagWidths;
    }

    private static readonly string[] DefaultWindows = [MetricWindow.Session, MetricWindow.Weekly, MetricWindow.Monthly];

    public int Dpi { get; }
    public int Height { get; }
    public int RowsPerBlock { get; }
    public int LogoSize { get; }
    public Font NumberFont { get; }
    public Font TagFont { get; }
    public int[][] BlockColumnWidths { get; }
    public int[][] BlockTagWidths { get; }

    public static WidgetGeometry Measure(ProviderState[] providers, int dpi, int height, bool twoRows)
    {
        int rowsPerBlock = twoRows ? 2 : 1;
        int ScalePixel(int value) => (int)Math.Round(value * dpi / 96d);
        int rowHeight = height / Math.Min(rowsPerBlock, providers.Length);
        int logoSize = Math.Clamp(rowHeight - ScalePixel(4), ScalePixel(8), ScalePixel(16));
        // Ajusta el contenido a la altura de cada fila en barras de tareas pequeñas.
        float numberPixels = Math.Clamp(rowHeight * (twoRows ? 0.75f : 0.70f), 9f * dpi / 96f, 15f * dpi / 96f);
        float tagPixels = Math.Clamp(rowHeight * 0.55f, 7f * dpi / 96f, (twoRows ? 10f : 10.5f) * dpi / 96f);
        var numberFont = new Font("Segoe UI", numberPixels, FontStyle.Bold, GraphicsUnit.Pixel);
        var tagFont = new Font("Segoe UI", tagPixels, FontStyle.Regular, GraphicsUnit.Pixel);
        using var measurement = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(measurement);
        using var format = StringFormat.GenericTypographic;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        float minColumnWidth = graphics.MeasureString("99%", numberFont, PointF.Empty, format).Width;
        int blockCount = (providers.Length + rowsPerBlock - 1) / rowsPerBlock;
        var blockColumnWidths = new int[blockCount][];
        var blockTagWidths = new int[blockCount][];
        for (int b = 0; b < blockCount; b++)
        {
            int first = b * rowsPerBlock;
            int end = Math.Min(first + rowsPerBlock, providers.Length);
            int colCount = 0;
            for (int p = first; p < end; p++)
                colCount = Math.Max(colCount, MetricCount(providers[p]));
            var cols = new int[colCount];
            var tags = new int[colCount];
            for (int i = 0; i < colCount; i++)
            {
                float maxWidth = minColumnWidth;
                // Cada columna reserva el ancho de su etiqueta habitual (a lo sumo hay tres columnas).
                float maxTagWidth = graphics.MeasureString(Texts.WindowTag(DefaultWindows[i]), tagFont, PointF.Empty, format).Width;
                for (int p = first; p < end; p++)
                {
                    var provider = providers[p];
                    if (i >= MetricCount(provider)) continue;
                    var metric = VisibleMetric(provider, i);
                    string text = HasNoReading(provider)
                        ? (i == 0 ? "!" : "")
                        : metric?.Text ?? "--";
                    if (text.Length > 0)
                        maxWidth = Math.Max(maxWidth, graphics.MeasureString(text, numberFont, PointF.Empty, format).Width);
                    string tag = Texts.WindowTag(metric?.Window);
                    if (tag.Length > 0)
                        maxTagWidth = Math.Max(maxTagWidth, graphics.MeasureString(tag, tagFont, PointF.Empty, format).Width);
                }
                cols[i] = (int)Math.Ceiling(maxWidth);
                tags[i] = (int)Math.Ceiling(maxTagWidth);
            }
            blockColumnWidths[b] = cols;
            blockTagWidths[b] = tags;
        }

        return new WidgetGeometry(dpi, height, rowsPerBlock, logoSize, numberFont, tagFont,
            blockColumnWidths, blockTagWidths);
    }

    // Ollama tiene dos ventanas en el plan antiguo y una (mensual) en el de créditos: se ajusta a lo leído.
    public static int MetricCount(ProviderState provider) => provider.Definition.Id switch
    {
        "opencode" => 3,
        "ollama" => Math.Clamp(provider.Reading.Metrics.Count(m => m.ShowInWidget), 1, 2),
        _ => 2
    };

    public static UsageMetric? VisibleMetric(ProviderState provider, int index) =>
        provider.Reading.Metrics.Where(m => m.ShowInWidget).ElementAtOrDefault(index);

    public static bool HasNoReading(ProviderState p) => p.Reading.Error is not null && p.UpdatedAt is null;

    public int Scale(int value) => (int)Math.Round(value * Dpi / 96d);

    public int MetricColumnWidth(int column, int tag) => column + (tag > 0 ? Scale(1) + tag : 0);

    public int BlockWidth(int blockIndex)
    {
        var cols = BlockColumnWidths[blockIndex];
        var tags = BlockTagWidths[blockIndex];
        int innerGap = Scale(6);
        int metricsWidth = Math.Max(0, cols.Length - 1) * innerGap;
        for (int i = 0; i < cols.Length; i++)
            metricsWidth += MetricColumnWidth(cols[i], tags[i]);
        return LogoSize + innerGap + metricsWidth;
    }

    public int Width
    {
        get
        {
            int blocks = BlockColumnWidths.Length;
            if (blocks == 0) return 0;
            int total = 2 * Scale(8) + Math.Max(0, blocks - 1) * Scale(18);
            for (int b = 0; b < blocks; b++)
                total += BlockWidth(b);
            return total;
        }
    }

    public void Dispose()
    {
        NumberFont.Dispose();
        TagFont.Dispose();
    }
}
