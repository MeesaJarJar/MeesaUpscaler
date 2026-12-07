using System.Diagnostics;
using FolderUpscaler.Core.Backends;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Final counters from one scheduled batch.
/// </summary>
internal sealed record BatchRunOutcome(int CompletedFiles, int FailedFiles, bool Cancelled);

/// <summary>
/// Groups files by a memory budget and processes whole files on a bounded worker pool.
/// </summary>
internal sealed class BatchRunner
{
    // Approximate RGBA output budget for one group. This allows several ordinary photos to
    // run together while a near-limit image still fits and runs mostly on its own.
    private const long GroupOutputPixelBudget = 300_000_000;

    private readonly IUpscaleBackend _backend;
    private readonly int _scale;
    private readonly int _workers;
    private readonly BatchProgressReporter _reporter;
    private readonly Action<string> _log;
    private readonly CancellationToken _cancellationToken;

    public BatchRunner(
        IUpscaleBackend backend,
        int scale,
        int workers,
        BatchProgressReporter reporter,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        _backend = backend;
        _scale = scale;
        _workers = workers;
        _reporter = reporter;
        _log = log;
        _cancellationToken = cancellationToken;
    }

    public BatchRunOutcome Run(IReadOnlyList<BatchFile> files)
    {
        int index = 0;
        bool cancelled = false;

        while (index < files.Count)
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            List<BatchFile> group = BuildGroup(files, ref index);
            if (group.Count == 0)
            {
                continue;
            }

            if (ProcessGroup(group))
            {
                cancelled = true;
                break;
            }
        }

        return new BatchRunOutcome(
            _reporter.CompletedFiles,
            _reporter.FailedFiles,
            cancelled);
    }

    private List<BatchFile> BuildGroup(
        IReadOnlyList<BatchFile> files,
        ref int index)
    {
        var selected = new List<BatchFile>(_workers);
        long outputPixels = 0;

        while (index < files.Count && selected.Count < _workers)
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                break;
            }

            BatchFile file = files[index];

            long estimate;
            try
            {
                estimate = EstimateOutputPixels(file);
            }
            catch (Exception ex)
            {
                index++;
                RecordFailure(file, ErrorText.Describe(ex));
                continue;
            }

            if (selected.Count > 0 && outputPixels + estimate > GroupOutputPixelBudget)
            {
                break;
            }

            index++;
            selected.Add(file);
            outputPixels += estimate;
        }

        return selected;
    }

    private long EstimateOutputPixels(BatchFile file)
    {
        ImageInfo info = Image.Identify(file.SourcePath);
        if (info.Width <= 0 || info.Height <= 0)
        {
            throw new InvalidOperationException("The image has no pixels.");
        }

        long pixels;
        try
        {
            pixels = checked((long)info.Width * info.Height * _scale * _scale);
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException(
                $"Image dimensions {info.Width}x{info.Height} cannot be scaled by {_scale} " +
                "without overflowing.");
        }

        if (pixels > ImageFileProcessor.MaxOutputPixels)
        {
            throw new InvalidOperationException(
                $"Output image would be {pixels:N0} pixels, which exceeds the " +
                $"{ImageFileProcessor.MaxOutputPixels:N0}-pixel safety limit.");
        }

        return pixels;
    }

    private void RecordFailure(BatchFile file, string message)
    {
        _reporter.FileStarted(file.RelativePath);
        _log($"FAILED {file.RelativePath}: {message}");
        _reporter.FileFinished(file.RelativePath, success: false);
    }

    private bool ProcessGroup(List<BatchFile> group)
    {
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = _workers,
            CancellationToken = _cancellationToken,
        };

        try
        {
            if (_workers == 1)
            {
                // Explicit Workers=1 keeps the original file-by-file order.
                foreach (BatchFile file in group)
                {
                    ProcessFile(file);
                }
            }
            else
            {
                Parallel.ForEach(group, options, ProcessFile);
            }

            return _cancellationToken.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    private void ProcessFile(BatchFile file)
    {
        if (_cancellationToken.IsCancellationRequested)
        {
            return;
        }

        _reporter.FileStarted(file.RelativePath);
        var watch = Stopwatch.StartNew();
        Image<Rgba32>? source = null;
        Image<Rgba32>? output = null;

        try
        {
            source = ImageFileProcessor.Decode(file, _scale, _log, _cancellationToken);
            _reporter.FileProgress(file.RelativePath, 1, 3);

            output = _backend.Upscale(source, _scale, _cancellationToken);
            _reporter.FileProgress(file.RelativePath, 2, 3);

            FileProcessingInfo processed = ImageFileProcessor.Save(source, output, file);

            string renameNote = string.Equals(
                    file.DestinationRelativePath,
                    file.RelativePath,
                    StringComparison.Ordinal)
                ? string.Empty
                : $" -> {file.DestinationRelativePath}";

            _log(
                $"OK {file.RelativePath}{renameNote} " +
                $"({processed.SourceWidth}x{processed.SourceHeight} -> " +
                $"{processed.OutputWidth}x{processed.OutputHeight}, " +
                $"{watch.Elapsed.TotalSeconds:0.0}s)");
            _reporter.FileFinished(file.RelativePath, success: true);
        }
        catch (OperationCanceledException)
        {
            _reporter.FileAbandoned(file.RelativePath);
        }
        catch (Exception ex)
        {
            _log($"FAILED {file.RelativePath}: {ErrorText.Describe(ex)}");
            _reporter.FileFinished(file.RelativePath, success: false);
        }
        finally
        {
            output?.Dispose();
            source?.Dispose();
        }
    }
}
