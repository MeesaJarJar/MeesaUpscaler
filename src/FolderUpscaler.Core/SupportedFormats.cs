namespace FolderUpscaler.Core;

/// <summary>
/// Image file formats supported by the upscaler.
/// </summary>
public static class SupportedFormats
{
    private static readonly string[] FormatExtensions =
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".webp",
        ".bmp",
        ".tif",
        ".tiff",
    };

    private static readonly HashSet<string> FormatSet =
        new(FormatExtensions, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyList<string> ReadOnlyExtensions =
        Array.AsReadOnly(FormatExtensions);

    /// <summary>
    /// Gets the supported file extensions, lowercase and including the leading dot.
    /// </summary>
    public static IReadOnlyList<string> Extensions => ReadOnlyExtensions;

    /// <summary>
    /// Determines whether the file at <paramref name="path"/> has a supported image extension.
    /// </summary>
    public static bool IsSupported(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string extension = Path.GetExtension(path);
        return extension.Length > 0 && FormatSet.Contains(extension);
    }
}
