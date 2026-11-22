using SixLabors.ImageSharp;

namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Final counters from one scheduled batch.
/// </summary>
internal sealed record BatchRunOutcome(int CompletedFiles, int FailedFiles, bool Cancelled);

/// <summary>
/// Groups files by a memory budget, builds tile jobs, and runs them on a bounded worker pool.
/// </summary>
internal sealed class BatchRunner
{
    // Approximate RGBA output budget for one group. This allows several ordinary photos to
    // run together while a near-limit image still fits and runs mostly on its own.
    private const long GroupOutputPixelBudget = 300_000_000;

    private readonly OnnxTileUpscaler _upscaler;
    private readonly int _scale;
    private readonly int _workers;
    private readonly BatchProgressReporter _reporter;
    private readonly Action<string> _log;
    private readonly CancellationToken _cancellationToken;

    public BatchRunner(
        OnnxTileUpscaler upscaler,
        int scale,
        int workers,
        BatchProgressReporter reporter,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        _upscaler = upscaler;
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
        var jobs = new List<ImageFileJob>(group.Count);
        var jobsSync = new object();

        void Decode(BatchFile file)
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _reporter.FileStarted(file.RelativePath);

            try
            {
                ImageFileJob job = ImageFileProcessor.Open(
                    file,
                    _scale,
                    _log,
                    _cancellationToken);

                lock (jobsSync)
                {
                    jobs.Add(job);
                }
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
        }

        try
        {
            if (_workers == 1)
            {
                // Explicit Workers=1 keeps the original file-by-file decode order.
                foreach (BatchFile file in group)
                {
                    Decode(file);
                }
            }
            else
            {
                // Header reads and decodes are independent; overlap them up to the same
                // worker bound used for tiles. Failures are isolated per file.
                Parallel.ForEach(
                    group,
                    new ParallelOptions { MaxDegreeOfParallelism = _workers },
                    Decode);
            }

            if (jobs.Count == 0)
            {
                return _cancellationToken.IsCancellationRequested;
            }

            if (_cancellationToken.IsCancellationRequested)
            {
                foreach (ImageFileJob job in jobs)
                {
                    CleanupJob(job);
                }

                return true;
            }

            int tileCount = 0;
            foreach (ImageFileJob job in jobs)
            {
                tileCount += job.Tiles.Length;
            }

            var tileJobs = new TileJob[tileCount];
            int cursor = 0;
            foreach (ImageFileJob job in jobs)
            {
                foreach (TilePlan tile in job.Tiles)
                {
                    tileJobs[cursor++] = new TileJob(job, tile);
                }
            }

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = _workers,
                CancellationToken = _cancellationToken,
            };

            bool cancelled = false;
            try
            {
                Parallel.ForEach(
                    tileJobs,
                    options,
                    static () => new TileBuffers(),
                    (tileJob, _, buffers) =>
                    {
                        ProcessTile(tileJob, buffers);
                        return buffers;
                    },
                    static _ => { });
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            finally
            {
                foreach (ImageFileJob job in jobs)
                {
                    CleanupJob(job);
                }
            }

            return cancelled || _cancellationToken.IsCancellationRequested;
        }
        finally
        {
            // Idempotent: finalization/cleanup normally disposes each job already.
            foreach (ImageFileJob job in jobs)
            {
                job.Dispose();
            }
        }
    }

    private void ProcessTile(TileJob tileJob, TileBuffers buffers)
    {
        ImageFileJob job = tileJob.Job;
        EngineDiagnostics.TileStarted();

        try
        {
            if (Volatile.Read(ref job.Failed) != 0 ||
                _cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                ImageFileProcessor.ProcessTile(
                    job,
                    tileJob.Tile,
                    buffers,
                    _upscaler,
                    _scale);

                int done = Interlocked.Increment(ref job.TilesDone);
                _reporter.TileProgress(job.File.RelativePath, done, job.Tiles.Length);
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref job.Failed, 1) == 0)
                {
                    job.SetFailureMessage(ErrorText.Describe(ex));
                }
            }
        }
        finally
        {
            EngineDiagnostics.TileFinished();

            if (Interlocked.Decrement(ref job.RemainingTiles) == 0)
            {
                FinalizeJob(job);
            }
        }
    }

    private void FinalizeJob(ImageFileJob job)
    {
        if (Interlocked.Exchange(ref job.Finalized, 1) != 0)
        {
            return;
        }

        bool failed = Volatile.Read(ref job.Failed) != 0;
        bool complete =
            !failed &&
            Volatile.Read(ref job.TilesDone) == job.Tiles.Length;

        if (!complete)
        {
            try
            {
                if (failed)
                {
                    _log(
                        $"FAILED {job.File.RelativePath}: " +
                        $"{job.FailureMessage ?? "tile processing failed"}");
                    _reporter.FileFinished(job.File.RelativePath, success: false);
                }
                else
                {
                    _reporter.FileAbandoned(job.File.RelativePath);
                }
            }
            finally
            {
                job.Dispose();
            }

            return;
        }

        FileProcessingInfo? info = null;
        string? error = null;
        try
        {
            info = ImageFileProcessor.FinishAndSave(job, _scale);
        }
        catch (Exception ex)
        {
            error = ErrorText.Describe(ex);
        }
        finally
        {
            job.Dispose();
        }

        if (info is { } processed)
        {
            string renameNote = string.Equals(
                    job.File.DestinationRelativePath,
                    job.File.RelativePath,
                    StringComparison.Ordinal)
                ? string.Empty
                : $" -> {job.File.DestinationRelativePath}";

            _log(
                $"OK {job.File.RelativePath}{renameNote} " +
                $"({processed.SourceWidth}x{processed.SourceHeight} -> " +
                $"{processed.OutputWidth}x{processed.OutputHeight}, " +
                $"{job.Watch.Elapsed.TotalSeconds:0.0}s)");
            _reporter.FileFinished(job.File.RelativePath, success: true);
        }
        else
        {
            _log($"FAILED {job.File.RelativePath}: {error}");
            _reporter.FileFinished(job.File.RelativePath, success: false);
        }
    }

    private void CleanupJob(ImageFileJob job)
    {
        if (Interlocked.Exchange(ref job.Finalized, 1) != 0)
        {
            return;
        }

        try
        {
            if (Volatile.Read(ref job.Failed) != 0)
            {
                _log(
                    $"FAILED {job.File.RelativePath}: " +
                    $"{job.FailureMessage ?? "tile processing failed"}");
                _reporter.FileFinished(job.File.RelativePath, success: false);
            }
            else
            {
                // Cancellation or an abandoned group: never save a partially tiled file.
                _reporter.FileAbandoned(job.File.RelativePath);
            }
        }
        finally
        {
            job.Dispose();
        }
    }

    private readonly record struct TileJob(ImageFileJob Job, TilePlan Tile);
}
