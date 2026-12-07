using System.Reflection;
using FolderUpscaler.Core.Backends;

namespace FolderUpscaler;

internal static class AppInfo
{
    public const string ProductName = "MeesaJarJarsMassUpscaler";
    public const string Title = "MeesaJarJar's Mass Upscaler";
    public const string Subtitle = "Local batch upscaling — offline, private";
    public const string ModelName = "Real-ESRGAN x4plus";

    /// <summary>
    /// Gets the user-facing name of a super-resolution backend.
    /// </summary>
    public static string BackendDisplayName(BackendKind backend) => backend switch
    {
        BackendKind.Kandinsky => "Kandinsky ImageSR 2.0",
        _ => ModelName,
    };

    private const string IconResourceName = "FolderUpscaler.app.ico";
    private const string LicenseResourceName = "FolderUpscaler.LICENSE.txt";
    private const string NoticesResourceName = "FolderUpscaler.THIRD-PARTY-NOTICES.txt";

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static string VersionLabel => $"v{Version}";

    public static Icon LoadIcon(int size)
    {
        try
        {
            byte[] bytes = ReadEmbeddedBytes(IconResourceName);
            using var stream = new MemoryStream(bytes, writable: false);
            using var source = new Icon(stream, new Size(size, size));
            return (Icon)source.Clone();
        }
        catch
        {
            // A missing or damaged icon must never prevent the app from starting.
            return (Icon)SystemIcons.Application.Clone();
        }
    }

    public static string ReadLicense() => ReadEmbeddedText(LicenseResourceName);

    public static string ReadThirdPartyNotices() => ReadEmbeddedText(NoticesResourceName);

    private static string ReadEmbeddedText(string resourceName)
    {
        try
        {
            using Stream? stream = typeof(AppInfo).Assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                return $"(Embedded resource '{resourceName}' was not found in this build.)";
            }

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            return $"(Could not read embedded resource '{resourceName}': {ex.Message})";
        }
    }

    private static byte[] ReadEmbeddedBytes(string resourceName)
    {
        using Stream? stream = typeof(AppInfo).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            throw new InvalidOperationException($"Embedded resource '{resourceName}' was not found.");
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
