using System.Drawing.Drawing2D;

namespace UsageTray;

internal sealed partial class ProviderPanel
{
    // Resaltado del pie con fundido corto, como los iconos de la barra de tareas (0 = sin resaltar, 1 = resaltado).
    private const int HoverInMilliseconds = 100, HoverOutMilliseconds = 200;

    private readonly Dictionary<Color, SolidBrush> _brushes = [];
    private FooterAction _hover, _pressed, _keyboardAction;
    private readonly double[] _hoverLevel = new double[3];
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 10 };
    private readonly System.Diagnostics.Stopwatch _hoverClock = new();

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.FillRectangle(BrushFor(_background), e.ClipRectangle);
        if (_dpi == 0) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        PaintContent(g);
        PaintFooter(g);
    }

    private void PaintContent(Graphics g)
    {
        var clip = g.Save();
        g.IntersectClip(Viewport);
        foreach (var item in _items)
        {
            var bounds = item.Bounds;
            bounds.Offset(0, Viewport.Top - _offset);
            if (!Viewport.IntersectsWith(bounds)) continue;
            PaintItem(g, item, bounds);
        }
        if (MaximumScroll > 0)
            FillPill(g, _dragOrigin is not null ? _secondary : Color.Gray, Thumb);
        g.Restore(clip);
    }

    private void PaintItem(Graphics g, LayoutItem item, Rectangle bounds)
    {
        if (item.Text is { } text)
        {
            var align = item.Style is TextStyle.Value or TextStyle.Amber or TextStyle.Red
                ? TextFormatFlags.Right : TextFormatFlags.Left;
            TextRenderer.DrawText(g, text, TextFont(item.Style), bounds, TextColor(item.Style),
                Wrap | align | TextFormatFlags.PreserveGraphicsClipping);
        }
        else if (item.Percent is { } percent)
        {
            FillPill(g, _track, bounds);
            int fill = (int)Math.Round(bounds.Width * Math.Clamp(percent, 0, 100) / 100);
            if (fill > 0)
                FillPill(g, BarColor(percent), bounds with { Width = fill });
        }
        else
            g.FillRectangle(BrushFor(_divider), bounds);
    }

    private void PaintFooter(Graphics g)
    {
        g.FillRectangle(BrushFor(_divider), Footer.X, Footer.Y, Footer.Width, 1);
        DrawAction(g, FooterAction.Refresh, _refreshing ? Texts.Refreshing : Texts.Refresh);
        DrawAction(g, FooterAction.Configure, Texts.PanelSettings);
        if (!_nativeBorder)
            ControlPaint.DrawBorder(g, ClientRectangle, _border, ButtonBorderStyle.Solid);
    }

    private void DrawAction(Graphics g, FooterAction action, string text)
    {
        var bounds = ActionBounds(action);
        bool enabled = IsEnabled(action);
        double level = enabled ? _hoverLevel[(int)action] : 0;
        bool pressed = enabled && _pressed == action && _hover == action;
        if (pressed || level > 0)
        {
            // Pulsado se ve al instante; el resaltado normal aparece y desaparece con fundido.
            var shade = _dark ? (pressed ? 75 : 57) : (pressed ? 221 : 235);
            var target = Color.FromArgb(shade, shade, shade);
            double amount = pressed ? 1 : level;
            FillRounded(g, Color.FromArgb(Mix(_background.R, target.R, amount), Mix(_background.G, target.G, amount),
                Mix(_background.B, target.B, amount)), bounds, Px(4));
        }
        TextRenderer.DrawText(g, text, _label, bounds, enabled ? _link : _secondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if (enabled && _keyboardAction == action) ControlPaint.DrawFocusRectangle(g, bounds, _link, _background);
    }

    private Font TextFont(TextStyle style) => style switch
    {
        TextStyle.Heading or TextStyle.Value or TextStyle.Amber or TextStyle.Red => _emphasis,
        TextStyle.Secondary => _meta,
        _ => _label
    };

    private Color TextColor(TextStyle style) => style switch
    {
        TextStyle.Secondary => _secondary,
        TextStyle.Error => _error,
        TextStyle.Amber => _amber,
        TextStyle.Red => _red,
        _ => _foreground
    };

    private static TextStyle ValueStyle(double? percent) => percent switch
    {
        >= CriticalPercent => TextStyle.Red,
        >= WarningPercent => TextStyle.Amber,
        _ => TextStyle.Value
    };

    private static Color BarColor(double percent) => percent switch
    {
        >= CriticalPercent => Color.FromArgb(240, 90, 90),
        >= WarningPercent => Color.FromArgb(239, 176, 39),
        _ => Color.FromArgb(93, 202, 90)
    };

    private SolidBrush BrushFor(Color color)
    {
        if (!_brushes.TryGetValue(color, out var brush)) _brushes[color] = brush = new SolidBrush(color);
        return brush;
    }

    private static int Mix(int from, int to, double amount) => (int)Math.Round(from + (to - from) * amount);

    // Lanza el fundido hacia el estado de resaltado actual.
    private void AnimateHover()
    {
        if (!AnimationsEnabled || !SystemAnimations())
        {
            for (int i = 0; i < _hoverLevel.Length; i++) _hoverLevel[i] = HoverTarget((FooterAction)i);
            Invalidate(Footer);
            return;
        }
        if (!_hoverTimer.Enabled) { _hoverClock.Restart(); _hoverTimer.Start(); }
        Invalidate(Footer);
    }

    private bool IsEnabled(FooterAction action) => action != FooterAction.Refresh || !_refreshing;

    private double HoverTarget(FooterAction action) => action != FooterAction.None
        && (_hover == action || _pressed == action) && IsEnabled(action) ? 1 : 0;

    private void StepHover()
    {
        double elapsed = _hoverClock.Elapsed.TotalMilliseconds;
        _hoverClock.Restart();
        bool moving = false;
        for (int i = 1; i < _hoverLevel.Length; i++)
        {
            double target = HoverTarget((FooterAction)i), level = _hoverLevel[i];
            if (target > level)
            {
                _hoverLevel[i] = Math.Min(target, level + elapsed / HoverInMilliseconds);
                moving |= _hoverLevel[i] < target;
            }
            else if (target < level)
            {
                _hoverLevel[i] = Math.Max(target, level - elapsed / HoverOutMilliseconds);
                moving |= _hoverLevel[i] > target;
            }
        }
        if (!moving) _hoverTimer.Stop();
        Invalidate(Footer);
    }

    // Redondeado del pie: resta un píxel en los bordes derecho e inferior.
    private void FillRounded(Graphics g, Color color, Rectangle bounds, int radius) =>
        FillShape(g, color, bounds, radius * 2, 1);

    // Píldora de las barras y del desplazador: el alto hace de diámetro y no resta bordes.
    private void FillPill(Graphics g, Color color, Rectangle bounds) =>
        FillShape(g, color, bounds, bounds.Height, 0);

    private void FillShape(Graphics g, Color color, Rectangle bounds, int diameter, int inset)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        int d = Math.Min(diameter, Math.Min(bounds.Width, bounds.Height));
        using var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d - inset, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d - inset, bounds.Bottom - d - inset, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d - inset, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(BrushFor(color), path);
    }
}
