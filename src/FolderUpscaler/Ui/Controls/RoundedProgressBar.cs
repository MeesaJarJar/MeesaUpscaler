using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FolderUpscaler.Ui.Controls;

internal sealed class RoundedProgressBar : Control
{
    private double _value;

    public RoundedProgressBar()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Height = 10;
        BackColor = Theme.Card;
        TrackColor = Color.FromArgb(0xE9, 0xED, 0xF5);
        BarColor = Theme.Accent;
        AccessibleRole = AccessibleRole.ProgressBar;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(value, 0d, 1d);
            if (Math.Abs(_value - clamped) < 0.0001d)
            {
                return;
            }

            _value = clamped;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color TrackColor { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BarColor { get; set; }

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

        float radius = bounds.Height / 2f;
        var track = new RectangleF(0f, 0f, bounds.Width, bounds.Height);
        using (GraphicsPath trackPath = Theme.RoundedRectangle(track, radius))
        using (var trackBrush = new SolidBrush(TrackColor))
        {
            e.Graphics.FillPath(trackBrush, trackPath);
        }

        if (_value <= 0d)
        {
            return;
        }

        float width = Math.Max(
            bounds.Height,
            (float)(bounds.Width * _value));
        if (width > bounds.Width)
        {
            width = bounds.Width;
        }

        var fill = new RectangleF(0f, 0f, width, bounds.Height);
        using GraphicsPath fillPath = Theme.RoundedRectangle(fill, radius);
        using var fillBrush = new LinearGradientBrush(
            new PointF(0f, 0f),
            new PointF(Math.Max(1f, width), 0f),
            Theme.Accent,
            Color.FromArgb(0x60, 0xA5, 0xFA));
        e.Graphics.FillPath(fillBrush, fillPath);
    }
}
