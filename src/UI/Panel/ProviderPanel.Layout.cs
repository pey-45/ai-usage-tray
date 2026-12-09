namespace UsageTray;

internal sealed partial class ProviderPanel
{
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl
        | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    // Umbrales de aviso del porcentaje (inclusivos).
    private const int WarningPercent = 75, CriticalPercent = 90;

    private readonly List<LayoutItem> _items = [];
    private ProviderContent[] _providers = [];
    private Font _emphasis = null!, _label = null!, _meta = null!;
    private bool _layoutDirty = true;
    private DateTime _layoutDate;
    private int _layoutWidth, _contentHeight;

    public void UpdateReading(ProviderState[] providers, bool refreshing)
    {
        var content = providers.Select(p => new ProviderContent(p.DisplayName,
            p.Reading.RetryAt is null ? p.Reading.Error : null, p.Reading.Metrics)).ToArray();
        if (content.Length != _providers.Length || content.Where((p, i) => p.Name != _providers[i].Name
            || p.Error != _providers[i].Error || !p.Metrics.SequenceEqual(_providers[i].Metrics)).Any())
        {
            _providers = content;
            _layoutDirty = true;
        }
        if (_refreshing != refreshing)
        {
            _refreshing = refreshing;
            Invalidate(Footer);
        }
        PositionPanel();
    }

    private void BuildLayout(int width, int dpi, DateTimeOffset now)
    {
        var date = now.ToLocalTime().Date;
        if (!_layoutDirty && _layoutWidth == width && _dpi == dpi && _layoutDate == date) return;
        if (_dpi != dpi)
        {
            if (_dpi != 0)
            {
                _offset = (int)Math.Round(_offset * (double)dpi / _dpi);
                DisposeFonts();
            }
            _dpi = dpi;
            _emphasis = new Font("Segoe UI Semibold", 15f * dpi / 96, FontStyle.Regular, GraphicsUnit.Pixel);
            _label = new Font("Segoe UI", 13f * dpi / 96, FontStyle.Regular, GraphicsUnit.Pixel);
            _meta = new Font("Segoe UI", 12f * dpi / 96, FontStyle.Regular, GraphicsUnit.Pixel);
        }
        _layoutDirty = false;
        _layoutWidth = width;
        _layoutDate = date;
        _items.Clear();
        int left = Px(16);
        int lineWidth = Math.Max(1, width - left - Px(18));
        int y = Px(14);
        foreach (var provider in _providers)
            y = AddProvider(provider, left, lineWidth, y, now);
        _contentHeight = y + Px(10);
        AccessibleDescription = string.Join(Environment.NewLine, _items.Where(item => item.Text is not null).Select(item => item.Text));
        Invalidate();
    }

    private int AddProvider(ProviderContent provider, int left, int lineWidth, int y, DateTimeOffset now)
    {
        if (_items.Count != 0)
        {
            y += Px(10);
            _items.Add(new(null, new Rectangle(left, y, lineWidth, 1)));
            y += Px(12);
        }

        AddText(ref y, left, lineWidth, provider.Name, TextStyle.Heading, Px(8));
        if (provider.Error is { } error) AddText(ref y, left, lineWidth, error.Message, TextStyle.Error, Px(8));
        for (int i = 0; i < provider.Metrics.Count; i++)
        {
            var metric = provider.Metrics[i];
            int gap = i + 1 == provider.Metrics.Count ? Px(4) : Px(11);
            int maxValueWidth = Math.Max(1, lineWidth * 3 / 5);
            int valueWidth = Math.Clamp(TextRenderer.MeasureText(metric.Text, _emphasis, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width, 1, maxValueWidth);
            var valueStyle = ValueStyle(metric.Percent);
            int labelWidth = Math.Max(1, lineWidth - valueWidth - Px(8));
            int labelHeight = Measure(metric.Label, _label, labelWidth);
            int valueHeight = Measure(metric.Text, _emphasis, valueWidth);
            int rowHeight = Math.Max(labelHeight, valueHeight);
            _items.Add(new(metric.Label, new Rectangle(left, y + rowHeight - labelHeight, labelWidth, labelHeight), TextStyle.Label));
            _items.Add(new(metric.Text, new Rectangle(left + lineWidth - valueWidth, y + rowHeight - valueHeight,
                valueWidth, valueHeight), valueStyle));
            y += rowHeight;

            if (metric.Percent is { } percent)
            {
                y += Px(4);
                _items.Add(new(null, new Rectangle(left, y, lineWidth, Px(6)), Percent: percent));
                y += Px(6);
            }

            if (metric.ResetAt is { } reset)
            {
                y += Px(3);
                AddText(ref y, left, lineWidth, Texts.FormatReset(reset, now), TextStyle.Secondary, 0);
            }
            y += gap;
        }
        if (provider.Metrics.Count == 0 && provider.Error is null)
            AddText(ref y, left, lineWidth, Texts.WaitingFirstQuery, TextStyle.Secondary, Px(4));
        return y;
    }

    private void AddText(ref int y, int left, int lineWidth, string text, TextStyle style, int gap)
    {
        int height = Measure(text, TextFont(style), lineWidth);
        _items.Add(new(text, new Rectangle(left, y, lineWidth, height), style));
        y += height + gap;
    }

    private static int Measure(string text, Font font, int width) =>
        TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), Wrap).Height;

    private enum TextStyle { Label, Heading, Value, Secondary, Error, Amber, Red }
    private enum FooterAction { None, Refresh, Configure }
    private readonly record struct ProviderContent(string Name, ProviderError? Error, IReadOnlyList<UsageMetric> Metrics);
    private readonly record struct LayoutItem(string? Text, Rectangle Bounds, TextStyle Style = TextStyle.Label, double? Percent = null);

    private Rectangle ActionBounds(FooterAction action)
    {
        int width = Math.Max(0, (Footer.Width - Px(36)) / 2);
        int left = Footer.Left + Px(14) + (action == FooterAction.Configure ? width + Px(8) : 0);
        return new Rectangle(left, Footer.Top + Px(6), width, Math.Max(0, Footer.Height - Px(12)));
    }

    private FooterAction HitAction(Point point) => ActionBounds(FooterAction.Configure).Contains(point)
        ? FooterAction.Configure : IsEnabled(FooterAction.Refresh) && ActionBounds(FooterAction.Refresh).Contains(point)
        ? FooterAction.Refresh : FooterAction.None;
}
