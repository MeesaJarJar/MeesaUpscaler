using FolderUpscaler.Core.Backends;

namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Full paths that have passed request validation.
/// </summary>
internal sealed record ValidatedBatch(string InputRoot, string OutputRoot, FileNameRenamer? Renamer);

/// <summary>
/// Validates a <see cref="BatchRequest"/> synchronously before any background work begins.
/// </summary>
internal static class BatchValidator
{
    public static ValidatedBatch Validate(BatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.InputFolder))
        {
            throw new ArgumentException("Input folder is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.OutputFolder))
        {
            throw new ArgumentException("Output folder is required.", nameof(request));
        }

        if (request.Scale is not (2 or 3 or 4))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.Scale,
                "Scale must be 2, 3, or 4.");
        }

        if (request.Workers < 0 || request.Workers > BatchRequest.MaxWorkers)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.Workers,
                $"Workers must be 0 (Auto) or between 1 and {BatchRequest.MaxWorkers}.");
        }

        if (!Enum.IsDefined(request.Backend))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.Backend,
                $"{nameof(request.Backend)} must be {nameof(BackendKind.Esrgan)} or " +
                $"{nameof(BackendKind.Kandinsky)}.");
        }

        if (request.Creativity is < 0 or > 8)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                request.Creativity,
                "Creativity must be between 0 and 8.");
        }

        string inputRoot = GetFullPath(request.InputFolder, "input");
        string outputRoot = GetFullPath(request.OutputFolder, "output");

        if (!Directory.Exists(inputRoot))
        {
            throw new DirectoryNotFoundException($"Input folder does not exist: {inputRoot}");
        }

        if (File.Exists(outputRoot))
        {
            throw new IOException($"Output folder path points to an existing file: {outputRoot}");
        }

        if (string.Equals(
                Path.TrimEndingDirectorySeparator(inputRoot),
                Path.TrimEndingDirectorySeparator(outputRoot),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Output folder must be different from the input folder.",
                nameof(request));
        }

        FileNameRenamer? renamer;
        try
        {
            renamer = FileNameRenamer.Create(
                request.FileNamePattern,
                request.FileNameReplacement ?? string.Empty);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException(ex.Message, nameof(request), ex);
        }

        return new ValidatedBatch(inputRoot, outputRoot, renamer);
    }

    private static string GetFullPath(string path, string label)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"The {label} folder path is invalid: {path}", nameof(path), ex);
        }
    }
}
