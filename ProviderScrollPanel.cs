using System.Drawing.Drawing2D;

namespace UsageTray;

// Own the viewport instead of showing the native light scrollbar in a dark panel.
internal sealed class ProviderScrollPanel : UserControl, IMessageFilter
{
    private readonly Panel _viewport = new() { AutoScroll = false };
    public FlowLayoutPanel Items { get; } = new() { FlowDirection = FlowDirection.TopDown,
        WrapContents = false, Padding = new Padding(12), AutoScroll = false };
    private int _offset, _maximum, _dragOrigin, _dragOffset;
    private bool _dragging, _layingOut;
    private int _wheelRemainder;
    public int ScrollOffset => _offset;
    private int GutterWidth => LogicalToDeviceUnits(14);
    public int ContentWidth => Math.Max(1, ClientSize.Width - GutterWidth - Items.Padding.Horizontal);

    public ProviderScrollPanel()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.Selectable, true);
        _viewport.Controls.Add(Items);
        Controls.Add(_viewport);
        Application.AddMessageFilter(this);
    }

    public void RefreshRange()
    {
        if (_layingOut || IsDisposed) return;
        _layingOut = true;
        try
        {
            _viewport.Bounds = new Rectangle(0, 0, Math.Max(1, ClientSize.Width - GutterWidth), Height);
            int contentHeight = Items.GetPreferredSize(new Size(_viewport.Width, 0)).Height;
            Items.Size = new Size(_viewport.Width, Math.Max(Height, contentHeight));
            _maximum = Math.Max(0, contentHeight - Height);
            ScrollTo(_offset);
        }
        finally { _layingOut = false; }
    }

    public void ScrollTo(int offset)
    {
        _offset = Math.Clamp(offset, 0, _maximum);
        Items.Top = -_offset;
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); RefreshRange(); }

    private Rectangle Thumb
    {
        get
        {
            int width = Math.Max(4, (int)Math.Round(5 * DeviceDpi / 96d));
            int height = Math.Min(Height, Math.Max(24, (int)((double)Height * Height / Math.Max(1, Height + _maximum))));
            int top = _maximum == 0 ? 0 : (int)((double)_offset / _maximum * (Height - height));
            return new Rectangle(Width - width - 4, top, width, height);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_maximum == 0) return;
        var thumb = Thumb;
        if (thumb.Height < thumb.Width) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = new GraphicsPath();
        shape.AddArc(thumb.X, thumb.Y, thumb.Width, thumb.Width, 180, 180);
        shape.AddArc(thumb.X, thumb.Bottom - thumb.Width, thumb.Width, thumb.Width, 0, 180);
        shape.CloseFigure();
        using var brush = new SolidBrush(_dragging ? Color.FromArgb(170, 170, 170) : Color.FromArgb(110, 110, 110));
        e.Graphics.FillPath(brush, shape);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _maximum == 0) return;
        Focus();
        if (!Thumb.Contains(e.Location))
            ScrollTo((int)((double)(e.Y - Thumb.Height / 2) / Math.Max(1, Height - Thumb.Height) * _maximum));
        _dragging = true;
        _dragOrigin = e.Y;
        _dragOffset = _offset;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) ScrollTo(_dragOffset + (int)((double)(e.Y - _dragOrigin) * _maximum / Math.Max(1, Height - Thumb.Height)));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _dragging) Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture || !_dragging) return;
        _dragging = false;
        Invalidate();
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != 0x020A || !Visible || FindForm() != Form.ActiveForm
            || !RectangleToScreen(ClientRectangle).Contains(Cursor.Position)) return false;
        int delta = (short)((long)m.WParam >> 16);
        ScrollWheel(delta, SystemInformation.MouseWheelScrollLines);
        return true;
    }

    internal void ScrollWheel(int delta, int lines)
    {
        if (lines == 0 || _maximum == 0) return;
        const int wheelDelta = 120;
        int accumulated = _wheelRemainder + delta;
        int steps = accumulated / wheelDelta;
        _wheelRemainder = accumulated % wheelDelta;
        ScrollTo(_offset - steps * (lines < 0 ? Height : lines * Font.Height));
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int next = e.KeyCode switch {
            Keys.Up => _offset - Font.Height, Keys.Down => _offset + Font.Height,
            Keys.PageUp => _offset - Height, Keys.PageDown => _offset + Height,
            Keys.Home => 0, Keys.End => _maximum, _ => _offset
        };
        ScrollTo(next);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Application.RemoveMessageFilter(this);
        base.Dispose(disposing);
    }
}
