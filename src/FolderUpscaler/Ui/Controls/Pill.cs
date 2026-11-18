using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FolderUpscaler.Ui.Controls;

internal sealed class Pill : Control
{
    private Color _fillColor = Theme.AccentSoft;
    private Color _borderColor = Color.FromArgb(0xC7, 0xD2, 0xFE);
    private Color _textColor = Color.FromArgb(0x37, 0x30, 0xA3);

    public Pill()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        AutoSize = true;
        BackColor = Theme.Background;
        ForeColor = _textColor;
        AccessibleRole = AccessibleRole.StaticText;
        UpdateSize();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor
    {
        get => _fillColor;
        set
        {
            _fillColor = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor
    {
        get => _borderColor;
        set
        {
            _borderColor = value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color TextColor
    {
        get => _textColor;
        set
        {
            _textColor = value;
            ForeColor = value;
            Invalidate();
        }
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size textSize = TextRenderer.MeasureText(Text, Font);
        int horizontal = Theme.Scale(this, 10);
        int vertical = Theme.Scale(this, 4);
        return new Size(textSize.Width + (horizontal * 2), textSize.Height + (vertical * 2));
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        UpdateSize();
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateSize();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

        Rectangle bounds = ClientRectangle;
        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        var rectangle = new RectangleF(0.5f, 0.5f, bounds.Width - 1f, bounds.Height - 1f);
        using GraphicsPath path = Theme.RoundedRectangle(rectangle, bounds.Height / 2f);
        using (var fill = new SolidBrush(FillColor))
        {
            e.Graphics.FillPath(fill, path);
        }

        using (var border = new Pen(BorderColor, 1f))
        {
            e.Graphics.DrawPath(border, path);
        }

        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            bounds,
            TextColor,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix);
    }

    private void UpdateSize()
    {
        if (!AutoSize)
        {
            return;
        }

        Size preferred = GetPreferredSize(Size.Empty);
        if (Size != preferred)
        {
            Size = preferred;
        }
    }
}
