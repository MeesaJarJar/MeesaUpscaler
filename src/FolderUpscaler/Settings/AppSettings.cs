using System.Text.Json;
using FolderUpscaler.Core.Backends;

namespace FolderUpscaler.Settings;

internal sealed class AppSettings
{
    private const int MaxWorkers = 64;

    public string InputFolder { get; set; } = string.Empty;

    public string OutputFolder { get; set; } = string.Empty;

    public string FileNamePattern { get; set; } = string.Empty;

    public string FileNameReplacement { get; set; } = string.Empty;

    public int Scale { get; set; } = 4;

    public bool SkipExisting { get; set; } = true;

    public bool UseGpu { get; set; } = true;

    public bool DownscaleToOriginal { get; set; }

    public int Workers { get; set; }

    public BackendKind Backend { get; set; } = BackendKind.Esrgan;

    public int Creativity { get; set; } = 4;

    public int WindowX { get; set; } = int.MinValue;

    public int WindowY { get; set; } = int.MinValue;

    public int WindowWidth { get; set; } = 1000;

    public int WindowHeight { get; set; } = 1016;

    // Null for settings files written before layout versioning. New defaults set this to 3.
    public int? LayoutVersion { get; set; }

    public bool Maximized { get; set; }

    public static string SettingsFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FolderUpscaler");

    public static string SettingsPath => Path.Combine(SettingsFolder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return CreateDefault();
            }

            string json = File.ReadAllText(SettingsPath);
            AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(json);
            if (settings is null)
            {
                return CreateDefault();
            }

            if (settings.Scale is not (2 or 3 or 4))
            {
                settings.Scale = 4;
            }

            settings.Workers = Math.Clamp(settings.Workers, 0, MaxWorkers);

            if (!Enum.IsDefined(settings.Backend))
            {
                settings.Backend = BackendKind.Esrgan;
            }

            settings.Creativity = Math.Clamp(settings.Creativity, 0, 8);

            // Grow layouts saved before the taller File names/options UI by 10% once.
            if (settings.LayoutVersion is null or < 2)
            {
                settings.WindowHeight = (int)Math.Ceiling(settings.WindowHeight * 1.10);
            }

            // The Options card grew once more for the model selector. Its existing saved size
            // already clears the new minimum, so keep the user's window size untouched.
            if (settings.LayoutVersion is null or < 3)
            {
                settings.LayoutVersion = 3;
            }

            // JSON null is possible for these optional text settings.
            settings.FileNamePattern = settings.FileNamePattern ?? string.Empty;
            settings.FileNameReplacement = settings.FileNameReplacement ?? string.Empty;

            return settings;
        }
        catch
        {
            // Corrupt or unreadable settings are never fatal: fall back to defaults.
            return CreateDefault();
        }
    }

    private static AppSettings CreateDefault() => new() { LayoutVersion = 3 };

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsFolder);
            string json = JsonSerializer.Serialize(
                this,
                new JsonSerializerOptions { WriteIndented = true });

            string temporaryPath = SettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, json);

            try
            {
                File.Move(temporaryPath, SettingsPath, overwrite: true);
            }
            catch
            {
                File.WriteAllText(SettingsPath, json);
                TryDelete(temporaryPath);
            }
        }
        catch
        {
            // Settings are a convenience; failures must not interrupt upscaling or shutdown.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }
}
