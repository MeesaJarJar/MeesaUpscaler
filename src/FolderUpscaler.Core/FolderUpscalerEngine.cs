using System.Diagnostics;
using FolderUpscaler.Core.Engine;

namespace FolderUpscaler.Core;

/// <summary>
/// Batch upscaler backed by the embedded Real-ESRGAN x4plus ONNX model.
/// </summary>
public sealed class FolderUpscalerEngine : IDisposable
{
    private const string ModelName = "Real-ESRGAN x4plus";

    private readonly SemaphoreSlim _runGate = new(1, 1);

    private OnnxTileUpscaler? _upscaler;
    private volatile bool _usedGpu;
    private bool _disposed;

    /// <summary>
    /// Creates a new engine. The model is loaded lazily on the first upscale run.
    /// </summary>
    public FolderUpscalerEngine()
    {
    }

    /// <summary>
    /// Gets a value indicating whether the most recent run used the GPU.
    /// </summary>
    public bool UsedGpu => _usedGpu;

    /// <summary>
    /// Upscales every supported image below the input folder, mirroring relative paths.
    /// Files and tiles are processed concurrently using the request's worker count.
    /// </summary>
    /// <exception cref="ArgumentException">A request value is invalid.</exception>
    /// <exception cref="DirectoryNotFoundException">The input folder does not exist.</exception>
    /// <exception cref="InvalidOperationException">Another batch is already running.</exception>
    public Task<BatchResult> UpscaleFolderAsync(
        BatchRequest request,
        IProgress<BatchProgress>? progress = null,
        IProgress<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        // Validation is deliberately synchronous so bad requests fail before any work starts.
        ValidatedBatch batch = BatchValidator.Validate(request);

        if (!_runGate.Wait(0))
        {
            throw new InvalidOperationException("An upscale batch is already running.");
        }

        return RunGuardedAsync(batch, request, progress, log, cancellationToken);
    }

    private async Task<BatchResult> RunGuardedAsync(
        ValidatedBatch batch,
        BatchRequest request,
        IProgress<BatchProgress>? progress,
        IProgress<string>? log,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(
                () => RunCore(batch, request, progress, log, cancellationToken),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _runGate.Release();
        }
    }

    private BatchResult RunCore(
        ValidatedBatch batch,
        BatchRequest request,
        IProgress<BatchProgress>? progress,
        IProgress<string>? log,
        CancellationToken cancellationToken)
    {
        _usedGpu = false;
        var runWatch = Stopwatch.StartNew();

        // Console and WinForms log sinks are generally not thread-safe; serialize reports
        // from concurrent workers at the engine boundary.
        var logSync = new object();
        void Log(string message)
        {
            if (log is null)
            {
                return;
            }

            lock (logSync)
            {
                log.Report(message);
            }
        }

        ScanResult scan = BatchScanner.Scan(
            batch.InputRoot,
            batch.OutputRoot,
            request.SkipExisting,
            batch.Renamer);
        int totalFiles = scan.Files.Count + scan.SkippedCount;

        Log($"Input: {batch.InputRoot}");
        Log($"Output: {batch.OutputRoot}");
        if (batch.Renamer is not null)
        {
            Log(
                $"Renaming output file names with /{request.FileNamePattern}/ -> " +
                $"\"{request.FileNameReplacement}\".");
        }

        Log($"Found {totalFiles} supported image(s); {scan.SkippedCount} already exist at the destination.");

        var reporter = new BatchProgressReporter(
            progress,
            totalFiles,
            scan.SkippedCount,
            runWatch);

        reporter.ReportInitial();

        if (scan.Files.Count == 0)
        {
            runWatch.Stop();
            reporter.ReportFinal();
            Log(scan.SkippedCount > 0
                ? "Nothing to do; every destination file already exists."
                : "Nothing to do; no supported image files were found.");

            return new BatchResult
            {
                TotalFiles = totalFiles,
                SkippedFiles = scan.SkippedCount,
                Elapsed = runWatch.Elapsed,
                UsedGpu = false,
                WorkersUsed = 0,
            };
        }

        if (cancellationToken.IsCancellationRequested)
        {
            runWatch.Stop();
            Log("Cancelled before any file was processed.");
            reporter.ReportFinal();

            return new BatchResult
            {
                TotalFiles = totalFiles,
                SkippedFiles = scan.SkippedCount,
                Elapsed = runWatch.Elapsed,
                Cancelled = true,
                UsedGpu = false,
                WorkersUsed = 0,
            };
        }

        EngineDiagnostics.Reset();

        int plannedWorkers = WorkerCount.Resolve(request.Workers, request.UseGpu);
        OnnxTileUpscaler upscaler = GetOrCreateUpscaler(request.UseGpu, plannedWorkers, Log);
        _usedGpu = upscaler.UsesGpu;

        int workers = WorkerCount.ResolveActual(request.Workers, upscaler.UsesGpu);
        string workerKind = request.Workers == 0 ? "Auto" : "explicit";
        Log(upscaler.UsesGpu
            ? $"Workers: {workers} ({workerKind}), GPU sessions: {upscaler.SessionCount}."
            : $"Workers: {workers} ({workerKind}), CPU session: shared (serialized inference).");

        var runner = new BatchRunner(
            upscaler,
            request.Scale,
            workers,
            reporter,
            Log,
            cancellationToken);

        BatchRunOutcome outcome = runner.Run(scan.Files);
        runWatch.Stop();
        reporter.ReportFinal();

        string status = outcome.Cancelled ? "Cancelled" : "Finished";
        string mode = upscaler.UsesGpu
            ? $"GPU/DirectML, {upscaler.SessionCount} session(s)"
            : "CPU";

        Log(
            $"{status}: {outcome.CompletedFiles} processed, {scan.SkippedCount} skipped, " +
            $"{outcome.FailedFiles} failed, {totalFiles} total in " +
            $"{runWatch.Elapsed:hh\\:mm\\:ss} ({mode}, {workers} worker(s), {ModelName}).");

        return new BatchResult
        {
            TotalFiles = totalFiles,
            ProcessedFiles = outcome.CompletedFiles,
            SkippedFiles = scan.SkippedCount,
            FailedFiles = outcome.FailedFiles,
            Elapsed = runWatch.Elapsed,
            Cancelled = outcome.Cancelled,
            UsedGpu = upscaler.UsesGpu,
            WorkersUsed = workers,
        };
    }

    private OnnxTileUpscaler GetOrCreateUpscaler(
        bool useGpu,
        int workers,
        Action<string> log)
    {
        if (_upscaler is { } existing)
        {
            // Key the cache on the requested mode, not the actual provider, so a GPU request
            // that fell back to CPU does not retry and rebuild the pool on every run.
            if (existing.RequestedGpu == useGpu &&
                existing.RequestedWorkers == workers)
            {
                log(
                    $"Using cached {ModelName} session pool on {existing.ModeDescription} " +
                    $"({existing.SessionCount} session(s), {workers} worker(s)).");
                return existing;
            }

            log(
                $"Execution mode or worker count changed " +
                $"({(useGpu ? "GPU requested" : "CPU requested")}, {workers} worker(s)); " +
                "recreating the model session pool.");
            existing.Dispose();
            _upscaler = null;
        }

        OnnxTileUpscaler created = OnnxTileUpscaler.Create(useGpu, workers, log);
        _upscaler = created;
        return created;
    }

    /// <summary>
    /// Disposes the cached model session pool. Waits for an active batch to finish first.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _runGate.Wait();
        try
        {
            _upscaler?.Dispose();
            _upscaler = null;
        }
        finally
        {
            _runGate.Release();
            _runGate.Dispose();
        }
    }
}
