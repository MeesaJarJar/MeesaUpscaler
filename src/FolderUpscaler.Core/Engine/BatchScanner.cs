namespace FolderUpscaler.Core.Engine;

/// <summary>
/// One source file selected for processing.
/// </summary>
internal sealed record BatchFile(string SourcePath, string RelativePath, string DestinationPath);

/// <summary>
/// Result of scanning an input folder.
/// </summary>
internal sealed record ScanResult(IReadOnlyList<BatchFile> Files, int SkippedCount);

/// <summary>
/// Recursively discovers supported images while avoiding the output subtree and reparse points.
/// </summary>
internal static class BatchScanner
{
    public static ScanResult Scan(string inputRoot, string outputRoot, bool skipExisting)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
            MatchCasing = MatchCasing.CaseInsensitive,
        };

        string outputPrefix = Path.TrimEndingDirectorySeparator(outputRoot) +
                              Path.DirectorySeparatorChar;

        var files = new List<BatchFile>();
        int skipped = 0;

        foreach (string path in Directory.EnumerateFiles(inputRoot, "*", options))
        {
            if (!SupportedFormats.IsSupported(path))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            // Never treat files in the output folder as input, even when it is nested in the input tree.
            if (fullPath.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relativePath;
            try
            {
                relativePath = Path.GetRelativePath(inputRoot, fullPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!IsSafeRelativePath(relativePath))
            {
                continue;
            }

            string destinationPath = Path.Combine(outputRoot, relativePath);
            if (skipExisting && File.Exists(destinationPath))
            {
                skipped++;
                continue;
            }

            files.Add(new BatchFile(fullPath, relativePath, destinationPath));
        }

        files.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));
        return new ScanResult(files, skipped);
    }

    private static bool IsSafeRelativePath(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || Path.IsPathRooted(relativePath))
        {
            return false;
        }

        if (relativePath == ".." ||
            relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }
}
