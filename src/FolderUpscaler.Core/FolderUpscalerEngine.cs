using System.Diagnostics;
using FolderUpscaler.Core.Backends;
using FolderUpscaler.Core.Engine;

namespace FolderUpscaler.Core;

/// <summary>
/// Batch upscaler that can run either the embedded Real-ESRGAN ONNX model or the
/// Kandinsky ImageSR 2.0 sidecar.
/// </summary>
public sealed class FolderUpscalerEngine : IDisposable
{
    private readonly SemaphoreSlim _runGate = new(1, 1);

    private IUpscaleBackend? _backend;
    private BackendKind _backendKind;
    private bool _backendRequestedGpu;
    private int _backendWorkers;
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
    /// Files are processed concurrently using the request's worker count.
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
        if (request.DownscaleToOriginal)
        {
            Log("Output size: original resolution (native 4x result downscaled to 1x).");
        }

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
                Backend = request.Backend,
                BackendName = BackendCatalog.DisplayName(request.Backend),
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
                Backend = request.Backend,
                BackendName = BackendCatalog.DisplayName(request.Backend),
            };
        }

        EngineDiagnostics.Reset();

        int plannedWorkers = WorkerCount.Resolve(request.Workers, request.UseGpu, request.Backend);
        if (request.Backend == BackendKind.Kandinsky &&
            request.Workers > WorkerCount.KandinskyMaxWorkers)
        {
            Log(
                $"Kandinsky: using {plannedWorkers} file worker(s); " +
                "inference is serialized on one GPU pipeline.");
        }

        IUpscaleBackend backend = GetOrCreateBackend(
            request.Backend,
            request.UseGpu,
            plannedWorkers,
            request.Creativity,
            Log);
        _usedGpu = backend.UsesGpu;

        int workers = WorkerCount.ResolveActual(request.Workers, backend.UsesGpu, request.Backend);
        string workerKind = request.Workers == 0 ? "Auto" : "explicit";
        LogWorkers(backend, workers, workerKind, Log);

        int outputScale = request.DownscaleToOriginal ? 1 : request.Scale;
        var runner = new BatchRunner(
            backend,
            outputScale,
            workers,
            reporter,
            Log,
            cancellationToken);

        BatchRunOutcome outcome = runner.Run(scan.Files);
        runWatch.Stop();
        reporter.ReportFinal();

        string status = outcome.Cancelled ? "Cancelled" : "Finished";
        string mode = backend.UsesGpu
            ? (backend is EsrganBackend esrgan
                ? $"GPU/DirectML, {esrgan.SessionCount} session(s)"
                : backend.ModeDescription)
            : "CPU";

        Log(
            $"{status}: {outcome.CompletedFiles} processed, {scan.SkippedCount} skipped, " +
            $"{outcome.FailedFiles} failed, {totalFiles} total in " +
            $"{runWatch.Elapsed:hh\\:mm\\:ss} ({mode}, {workers} worker(s), {backend.DisplayName}).");

        return new BatchResult
        {
            TotalFiles = totalFiles,
            ProcessedFiles = outcome.CompletedFiles,
            SkippedFiles = scan.SkippedCount,
            FailedFiles = outcome.FailedFiles,
            Elapsed = runWatch.Elapsed,
            Cancelled = outcome.Cancelled,
            UsedGpu = backend.UsesGpu,
            WorkersUsed = workers,
            Backend = request.Backend,
            BackendName = backend.DisplayName,
        };
    }

    private static void LogWorkers(
        IUpscaleBackend backend,
        int workers,
        string workerKind,
        Action<string> log)
    {
        // The UI sniffs the "Workers:" prefix and the "CPU session: shared" phrase, so keep
        // both shapes for the Real-ESRGAN backend.
        if (backend is EsrganBackend esrgan)
        {
            log(esrgan.UsesGpu
                ? $"Workers: {workers} ({workerKind}), GPU sessions: {esrgan.SessionCount}."
                : $"Workers: {workers} ({workerKind}), CPU session: shared (serialized inference).");
            return;
        }

        log(
            $"Workers: {workers} ({workerKind}), {backend.DisplayName} on " +
            $"{backend.ModeDescription} (pipeline serialized).");
    }

    private IUpscaleBackend GetOrCreateBackend(
        BackendKind kind,
        bool useGpu,
        int workers,
        int creativity,
        Action<string> log)
    {
        if (_backend is { } existing)
        {
            // Key the cache on the requested mode, not the actual provider, so a GPU request
            // that fell back to CPU does not retry and rebuild the pool on every run.
            if (_backendKind == kind &&
                _backendRequestedGpu == useGpu &&
                _backendWorkers == workers)
            {
                if (existing is KandinskyBackend kandinsky)
                {
                    kandinsky.Creativity = creativity;
                }

                log(
                    $"Using cached {existing.DisplayName} backend on {existing.ModeDescription} " +
                    $"({workers} worker(s)).");
                return existing;
            }

            log(
                $"Upscale backend or worker count changed " +
                $"({(useGpu ? "GPU requested" : "CPU requested")}, {workers} worker(s)); " +
                "releasing the previous backend.");
            existing.Dispose();
            _backend = null;
        }

        IUpscaleBackend created;
        switch (kind)
        {
            case BackendKind.Kandinsky:
            {
                var kandinsky = new KandinskyBackend { Creativity = creativity };
                try
                {
                    kandinsky.Warmup(new ActionProgress<string>(log));
                }
                catch
                {
                    kandinsky.Dispose();
                    throw;
                }

                created = kandinsky;
                break;
            }

            case BackendKind.Esrgan:
            default:
            {
                EsrganBackend esrgan = EsrganBackend.Create(useGpu, workers, log);
                created = esrgan;
                created.Warmup(new ActionProgress<string>(log));
                break;
            }
        }

        _backend = created;
        _backendKind = kind;
        _backendRequestedGpu = useGpu;
        _backendWorkers = workers;
        return created;
    }

    /// <summary>
    /// Disposes the cached backend. Waits for an active batch to finish first.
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
            _backend?.Dispose();
            _backend = null;
        }
        finally
        {
            _runGate.Release();
            _runGate.Dispose();
        }
    }
}
