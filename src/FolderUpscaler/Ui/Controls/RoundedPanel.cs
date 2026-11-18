using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FolderUpscaler.Ui.Controls;

internal sealed class RoundedPanel : Panel
{
    private int _radius = 10;

    public RoundedPanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius
    {
        get => _radius;
        set
        {
            _radius = Math.Max(0, value);
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = Color.White;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = Color.Transparent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int BorderWidth { get; set; } = 1;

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

        int borderWidth = Math.Max(0, BorderWidth);
        var rectangle = new RectangleF(
            borderWidth / 2f,
            borderWidth / 2f,
            bounds.Width - borderWidth - 1f,
            bounds.Height - borderWidth - 1f);

        float radius = Theme.Scale(this, Radius);
        using GraphicsPath path = Theme.RoundedRectangle(rectangle, radius);
        using var fill = new SolidBrush(FillColor);
        e.Graphics.FillPath(fill, path);

        if (borderWidth > 0 && BorderColor.A > 0)
        {
            using var pen = new Pen(BorderColor, borderWidth);
            e.Graphics.DrawPath(pen, path);
        }
    }
}
