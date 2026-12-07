using FolderUpscaler.Core.Backends;

namespace FolderUpscaler.Core;

/// <summary>
/// Describes a folder upscale run.
/// </summary>
public sealed record BatchRequest
{
    /// <summary>
    /// Gets the folder that is scanned recursively for supported images.
    /// </summary>
    public required string InputFolder { get; init; }

    /// <summary>
    /// Gets the folder that receives the upscaled images.
    /// </summary>
    public required string OutputFolder { get; init; }

    /// <summary>
    /// Gets the upscale factor. Supported values are 2, 3, and 4.
    /// Ignored when <see cref="DownscaleToOriginal"/> is true.
    /// </summary>
    public int Scale { get; init; } = 4;

    /// <summary>
    /// Gets a value indicating whether the native 4x result should be downscaled back to the
    /// source image's original dimensions (1x). When true, <see cref="Scale"/> is ignored.
    /// </summary>
    public bool DownscaleToOriginal { get; init; }

    /// <summary>
    /// Gets a value indicating whether the DirectML GPU execution provider should be used when available.
    /// </summary>
    public bool UseGpu { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether existing destination files are left untouched.
    /// </summary>
    public bool SkipExisting { get; init; } = true;

    /// <summary>
    /// Gets the number of files/tiles that may be processed concurrently.
    /// Use 0 for Auto (recommended), or an explicit value from 1 to 64.
    /// </summary>
    public int Workers { get; init; }

    /// <summary>
    /// Gets an optional regular expression applied to each input file's base name
    /// (without extension) when building the destination file name.
    /// Null or empty preserves the input name.
    /// </summary>
    public string? FileNamePattern { get; init; }

    /// <summary>
    /// Gets the replacement text used with <see cref="FileNamePattern"/>.
    /// Supports .NET substitution syntax such as $1 and ${name}.
    /// </summary>
    public string FileNameReplacement { get; init; } = string.Empty;

    /// <summary>
    /// Gets the super-resolution backend used for the run.
    /// </summary>
    public BackendKind Backend { get; init; } = BackendKind.Esrgan;

    /// <summary>
    /// Gets the Kandinsky creativity level in the range 0..8. Ignored by other backends.
    /// </summary>
    public int Creativity { get; init; } = 4;

    /// <summary>Gets the maximum supported explicit worker count.</summary>
    public const int MaxWorkers = 64;
}

/// <summary>
/// Progress snapshot for a running batch.
/// </summary>
public sealed record BatchProgress
{
    /// <summary>Gets the total number of supported files found, including skipped files.</summary>
    public int TotalFiles { get; init; }

    /// <summary>Gets the number of files processed successfully so far.</summary>
    public int CompletedFiles { get; init; }

    /// <summary>Gets the number of files skipped because the destination existed.</summary>
    public int SkippedFiles { get; init; }

    /// <summary>Gets the number of files that failed so far.</summary>
    public int FailedFiles { get; init; }

    /// <summary>
    /// Gets a short UI label for the current work. This is one relative path while a single
    /// file is active, "N files in parallel" while several files are active, and the last
    /// file name when the batch has finished.
    /// </summary>
    public required string CurrentFile { get; init; }

    /// <summary>
    /// Gets the progress of the most advanced active file in the range 0..1.
    /// </summary>
    public double CurrentFileFraction { get; init; }

    /// <summary>
    /// Gets the number of files currently being decoded or processed in the active group.
    /// </summary>
    public int ActiveFiles { get; init; }

    /// <summary>Gets the overall progress of the batch in the range 0..1.</summary>
    public double OverallFraction { get; init; }

    /// <summary>Gets the wall-clock time elapsed since the run started.</summary>
    public TimeSpan Elapsed { get; init; }
}

/// <summary>
/// Summary of a completed or cancelled batch.
/// </summary>
public sealed record BatchResult
{
    /// <summary>Gets the total number of supported files found, including skipped files.</summary>
    public int TotalFiles { get; init; }

    /// <summary>Gets the number of files processed successfully.</summary>
    public int ProcessedFiles { get; init; }

    /// <summary>Gets the number of files skipped because the destination existed.</summary>
    public int SkippedFiles { get; init; }

    /// <summary>Gets the number of files that failed.</summary>
    public int FailedFiles { get; init; }

    /// <summary>Gets the wall-clock duration of the run.</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>Gets a value indicating whether the run was cancelled before processing every file.</summary>
    public bool Cancelled { get; init; }

    /// <summary>Gets a value indicating whether the run actually used the GPU.</summary>
    public bool UsedGpu { get; init; }

    /// <summary>
    /// Gets the number of worker slots used by the scheduler. This is 0 when no work was started.
    /// GPU runs may use fewer inference sessions than workers; see the log for details.
    /// </summary>
    public int WorkersUsed { get; init; }

    /// <summary>Gets the backend that produced this result.</summary>
    public BackendKind Backend { get; init; }

    /// <summary>Gets the user-facing backend display name, such as "Real-ESRGAN x4plus".</summary>
    public string BackendName { get; init; } = string.Empty;
}
