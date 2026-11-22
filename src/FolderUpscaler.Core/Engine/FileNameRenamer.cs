using System.Text.RegularExpressions;

namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Applies an optional regular-expression find/replace to the base name of an output file.
/// The extension is always preserved and the result is validated as a file name.
/// </summary>
internal sealed class FileNameRenamer
{
    private const int MaxFileNameLength = 255;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);

    private static readonly HashSet<string> ReservedDeviceNames = CreateReservedDeviceNames();

    private readonly Regex _pattern;
    private readonly string _replacement;

    private FileNameRenamer(Regex pattern, string replacement)
    {
        _pattern = pattern;
        _replacement = replacement;
    }

    /// <summary>
    /// Compiles the filename pattern, or returns null when no pattern is configured.
    /// </summary>
    /// <exception cref="ArgumentException">The pattern is not a valid regular expression.</exception>
    public static FileNameRenamer? Create(string? pattern, string replacement)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return null;
        }

        try
        {
            var regex = new Regex(
                pattern,
                RegexOptions.CultureInvariant,
                MatchTimeout);

            return new FileNameRenamer(regex, replacement ?? string.Empty);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException(
                $"The filename pattern is not a valid regular expression: {ex.Message}",
                nameof(pattern),
                ex);
        }
    }

    /// <summary>
    /// Renames <paramref name="fileName"/> with the configured pattern and replacement.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The pattern timed out or produced a file name that cannot be used.
    /// </exception>
    public string Rename(string fileName)
    {
        string extension = Path.GetExtension(fileName);
        string stem = Path.GetFileNameWithoutExtension(fileName);

        string renamedStem;
        try
        {
            renamedStem = _pattern.Replace(stem, _replacement);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new InvalidOperationException(
                $"The filename pattern '{_pattern}' timed out while renaming '{fileName}'. " +
                "Simplify the pattern or reduce backtracking.",
                ex);
        }

        string renamedName = renamedStem + extension;

        if (renamedStem.Length == 0 && stem.Length > 0)
        {
            throw new InvalidOperationException(
                $"The filename pattern produced an empty file name for '{fileName}' " +
                $"(result: '{renamedName}'). Adjust the pattern or replacement so the " +
                "base name is not empty.");
        }

        int invalidIndex = renamedStem.IndexOfAny(Path.GetInvalidFileNameChars());
        if (invalidIndex >= 0)
        {
            char invalid = renamedStem[invalidIndex];
            throw new InvalidOperationException(
                $"The filename pattern produced an invalid file name '{renamedName}' for " +
                $"'{fileName}': the character '{invalid}' is not allowed in file names. " +
                "Adjust the pattern or replacement.");
        }

        // Windows reserves any name whose first dot-delimited segment is a device name,
        // so "CON", "CON.png", and "CON.foo.png" are all reserved.
        int firstDot = renamedName.IndexOf('.');
        string firstSegment = firstDot < 0 ? renamedName : renamedName[..firstDot];
        if (ReservedDeviceNames.Contains(firstSegment))
        {
            throw new InvalidOperationException(
                $"The filename pattern produced the reserved Windows device name " +
                $"'{renamedName}' for '{fileName}'. Choose a different name.");
        }

        if (renamedStem.Length + extension.Length > MaxFileNameLength)
        {
            throw new InvalidOperationException(
                $"The filename pattern produced a file name that is too long for " +
                $"'{fileName}': '{renamedName}' is {renamedName.Length} characters, " +
                $"but the maximum is {MaxFileNameLength}. Choose a shorter name.");
        }

        return renamedName;
    }

    private static HashSet<string> CreateReservedDeviceNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON",
            "PRN",
            "AUX",
            "NUL",
        };

        for (int i = 1; i <= 9; i++)
        {
            names.Add($"COM{i}");
            names.Add($"LPT{i}");
        }

        return names;
    }
}
