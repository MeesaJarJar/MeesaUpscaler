using System.Drawing.Drawing2D;

namespace FolderUpscaler.Ui;

internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(0xF4, 0xF6, 0xFB);
    public static readonly Color Card = Color.FromArgb(0xFF, 0xFF, 0xFF);
    public static readonly Color Border = Color.FromArgb(0xE3, 0xE7, 0xEF);
    public static readonly Color BorderStrong = Color.FromArgb(0xD5, 0xDB, 0xE7);
    public static readonly Color Text = Color.FromArgb(0x11, 0x18, 0x27);
    public static readonly Color Muted = Color.FromArgb(0x6B, 0x72, 0x80);
    public static readonly Color Faint = Color.FromArgb(0x9C, 0xA3, 0xAF);
    public static readonly Color Accent = Color.FromArgb(0x25, 0x63, 0xEB);
    public static readonly Color AccentDark = Color.FromArgb(0x1D, 0x4E, 0xD8);
    public static readonly Color AccentSoft = Color.FromArgb(0xEE, 0xF2, 0xFF);
    public static readonly Color Success = Color.FromArgb(0x05, 0x96, 0x69);
    public static readonly Color SuccessSoft = Color.FromArgb(0xEC, 0xFD, 0xF5);
    public static readonly Color Warning = Color.FromArgb(0xD9, 0x77, 0x06);
    public static readonly Color WarningSoft = Color.FromArgb(0xFF, 0xF7, 0xED);
    public static readonly Color Error = Color.FromArgb(0xDC, 0x26, 0x26);
    public static readonly Color ErrorSoft = Color.FromArgb(0xFE, 0xF2, 0xF2);
    public static readonly Color LogBackground = Color.FromArgb(0x0B, 0x12, 0x20);
    public static readonly Color LogText = Color.FromArgb(0xD8, 0xE2, 0xF0);
    public static readonly Color LogMuted = Color.FromArgb(0x7C, 0x8C, 0xA6);
    public static readonly Color LogAccent = Color.FromArgb(0x93, 0xC5, 0xFD);
    public static readonly Color LogSuccess = Color.FromArgb(0x6E, 0xE7, 0xB7);
    public static readonly Color LogWarning = Color.FromArgb(0xF8, 0xC4, 0x71);
    public static readonly Color LogError = Color.FromArgb(0xFC, 0x9A, 0x9A);

    public static int Scale(Control control, int dip) =>
        Math.Max(1, (int)Math.Round(dip * control.DeviceDpi / 96.0));

    public static GraphicsPath RoundedRectangle(RectangleF rectangle, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.1f || rectangle.Width <= 0f || rectangle.Height <= 0f)
        {
            path.AddRectangle(rectangle);
            return path;
        }

        float diameter = Math.Min(
            Math.Min(radius * 2f, rectangle.Width),
            rectangle.Height);

        path.AddArc(rectangle.X, rectangle.Y, diameter, diameter, 180f, 90f);
        path.AddArc(rectangle.Right - diameter, rectangle.Y, diameter, diameter, 270f, 90f);
        path.AddArc(
            rectangle.Right - diameter,
            rectangle.Bottom - diameter,
            diameter,
            diameter,
            0f,
            90f);
        path.AddArc(rectangle.X, rectangle.Bottom - diameter, diameter, diameter, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    public static Color Blend(Color first, Color second, double amount)
    {
        double t = Math.Clamp(amount, 0d, 1d);
        return Color.FromArgb(
            (int)Math.Round(first.A + ((second.A - first.A) * t)),
            (int)Math.Round(first.R + ((second.R - first.R) * t)),
            (int)Math.Round(first.G + ((second.G - first.G) * t)),
            (int)Math.Round(first.B + ((second.B - first.B) * t)));
    }
}
