namespace FolderUpscaler.Ui;

internal sealed class UiFonts : IDisposable
{
    private static readonly Lazy<HashSet<string>> InstalledFamilies = new(
        () => FontFamily.Families
            .Select(static family => family.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));

    private readonly List<Font> _created = new();

    public UiFonts()
    {
        Body = Create("Segoe UI", 9f);
        BodyMedium = CreateSemiBold(9f);
        Small = Create("Segoe UI", 8.25f);
        SmallMedium = CreateSemiBold(8.25f);
        CardTitle = CreateSemiBold(10.5f);
        Title = CreateSemiBold(19f);
        Subtitle = Create("Segoe UI", 9f);
        Button = CreateSemiBold(10f);
        SmallButton = CreateSemiBold(8.25f);
        Badge = CreateSemiBold(8.25f);
        Percent = CreateSemiBold(12.5f);
        Mono = Create("Consolas", 9f, FontStyle.Regular, "Courier New");
    }

    public Font Body { get; }

    public Font BodyMedium { get; }

    public Font Small { get; }

    public Font SmallMedium { get; }

    public Font CardTitle { get; }

    public Font Title { get; }

    public Font Subtitle { get; }

    public Font Button { get; }

    public Font SmallButton { get; }

    public Font Badge { get; }

    public Font Percent { get; }

    public Font Mono { get; }

    public void Dispose()
    {
        foreach (Font font in _created)
        {
            font.Dispose();
        }

        _created.Clear();
    }

    private Font Create(string family, float size, FontStyle style = FontStyle.Regular)
    {
        string resolved = InstalledFamilies.Value.Contains(family) ? family : "Segoe UI";
        var font = new Font(resolved, size, style, GraphicsUnit.Point);
        _created.Add(font);
        return font;
    }

    private Font Create(string family, float size, FontStyle style, string fallbackFamily)
    {
        string resolved;
        if (InstalledFamilies.Value.Contains(family))
        {
            resolved = family;
        }
        else if (InstalledFamilies.Value.Contains(fallbackFamily))
        {
            resolved = fallbackFamily;
        }
        else
        {
            resolved = "Segoe UI";
        }

        var font = new Font(resolved, size, style, GraphicsUnit.Point);
        _created.Add(font);
        return font;
    }

    private Font CreateSemiBold(float size)
    {
        if (InstalledFamilies.Value.Contains("Segoe UI Semibold"))
        {
            return Create("Segoe UI Semibold", size);
        }

        return Create("Segoe UI", size, FontStyle.Bold);
    }
}
