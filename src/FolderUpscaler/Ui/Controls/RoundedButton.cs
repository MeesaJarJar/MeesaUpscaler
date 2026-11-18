using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FolderUpscaler.Ui.Controls;

internal sealed class RoundedButton : Button
{
    private bool _hovered;
    private bool _pressed;

    public RoundedButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
        Radius = 8;
        SurroundColor = Theme.Card;
        BackColor = SurroundColor;
        ForeColor = Theme.Text;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Primary { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color SurroundColor
    {
        get => BackColor;
        set
        {
            BackColor = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(SurroundColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        Rectangle bounds = ClientRectangle;
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        var rectangle = new RectangleF(0.5f, 0.5f, bounds.Width - 1f, bounds.Height - 1f);
        float radius = Theme.Scale(this, Radius);

        Color fill;
        Color border;
        Color text;

        if (!Enabled)
        {
            fill = Primary ? Color.FromArgb(0xBF, 0xCB, 0xDC) : Color.FromArgb(0xF3, 0xF4, 0xF7);
            border = Primary ? fill : Theme.Border;
            text = Primary ? Color.White : Theme.Faint;
        }
        else if (Primary)
        {
            fill = _pressed
                ? Theme.AccentDark
                : _hovered ? Color.FromArgb(0x1E, 0x57, 0xD8) : Theme.Accent;
            border = fill;
            text = Color.White;
        }
        else
        {
            fill = _pressed
                ? Color.FromArgb(0xEC, 0xF0, 0xF7)
                : _hovered ? Color.FromArgb(0xF7, 0xF9, 0xFD) : Theme.Card;
            border = _hovered ? Theme.Accent : Theme.BorderStrong;
            text = _hovered ? Theme.AccentDark : Theme.Text;
        }

        using GraphicsPath path = Theme.RoundedRectangle(rectangle, radius);
        using (var brush = new SolidBrush(fill))
        {
            e.Graphics.FillPath(brush, path);
        }

        if (border.A > 0)
        {
            using var pen = new Pen(border, 1f);
            e.Graphics.DrawPath(pen, path);
        }

        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            bounds,
            text,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix);

        if (Focused && ShowFocusCues)
        {
            Color focusColor = Primary
                ? Color.FromArgb(190, 255, 255, 255)
                : Theme.Accent;
            using var focusPen = new Pen(focusColor, 1f)
            {
                DashStyle = DashStyle.Dot,
            };
            Rectangle focusBounds = Rectangle.Inflate(bounds, -4, -4);
            e.Graphics.DrawRectangle(focusPen, focusBounds);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }

        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }
}
