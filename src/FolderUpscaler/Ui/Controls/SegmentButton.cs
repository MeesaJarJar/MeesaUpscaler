using System.Drawing.Drawing2D;

namespace FolderUpscaler.Ui.Controls;

internal sealed class SegmentButton : RadioButton
{
    private bool _hovered;

    public SegmentButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Appearance = Appearance.Button;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        AutoSize = false;
        Size = new Size(54, 32);
        TextAlign = ContentAlignment.MiddleCenter;
        Cursor = Cursors.Hand;
        BackColor = Theme.Card;
        ForeColor = Theme.Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Card);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        Rectangle bounds = ClientRectangle;
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        var rectangle = new RectangleF(0.5f, 0.5f, bounds.Width - 1f, bounds.Height - 1f);
        float radius = Theme.Scale(this, 7);

        Color fill = Checked
            ? Theme.Accent
            : !Enabled
                ? Color.FromArgb(0xF5, 0xF6, 0xF9)
                : _hovered ? Color.FromArgb(0xF1, 0xF5, 0xFF) : Color.FromArgb(0xF8, 0xFA, 0xFC);
        Color border = Checked
            ? Theme.Accent
            : _hovered ? Color.FromArgb(0xBF, 0xCE, 0xE8) : Theme.Border;
        Color text = Checked
            ? Color.White
            : Enabled ? Theme.Text : Theme.Faint;

        using GraphicsPath path = Theme.RoundedRectangle(rectangle, radius);
        using (var brush = new SolidBrush(fill))
        {
            e.Graphics.FillPath(brush, path);
        }

        using (var pen = new Pen(border, 1f))
        {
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
            TextFormatFlags.NoPrefix);

        if (Focused && ShowFocusCues)
        {
            Color focusColor = Checked ? Color.FromArgb(190, 255, 255, 255) : Theme.Accent;
            using var focusPen = new Pen(focusColor, 1f) { DashStyle = DashStyle.Dot };
            e.Graphics.DrawRectangle(focusPen, Rectangle.Inflate(bounds, -4, -4));
        }
    }

    protected override void OnMouseEnter(EventArgs eventargs)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(eventargs);
    }

    protected override void OnMouseLeave(EventArgs eventargs)
    {
        _hovered = false;
        Invalidate();
        base.OnMouseLeave(eventargs);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        Invalidate();
        base.OnCheckedChanged(e);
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
