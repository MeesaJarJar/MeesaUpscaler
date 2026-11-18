using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Owns a pool of Real-ESRGAN inference sessions and runs 224x224 padded tiles.
/// Callers supply their own input/output buffers, so one instance can be shared by
/// multiple workers for the lifetime of a batch.
/// </summary>
internal sealed class OnnxTileUpscaler : IDisposable
{
    internal const string ModelResourceName = "FolderUpscaler.Core.Assets.RealESRGAN_x4plus.onnx";
    internal const int ModelSourceBytes = 67_051_616;

    internal const string InputName = "input";
    internal const string OutputName = "output";

    internal const int InputElements = 3 * TileMath.ModelTileSize * TileMath.ModelTileSize;
    internal const int OutputElements = 3 * TileMath.ModelOutputSize * TileMath.ModelOutputSize;

    // The embedded model is 67 MB. Load and verify it once for the process, then hand the
    // same immutable byte array to every session in every pool.
    private static readonly Lazy<byte[]> CachedModelBytes = new(
        LoadModelBytesCore,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly TileSession[] _sessions;
    private readonly ConcurrentBag<TileSession> _idleSessions;
    private readonly SemaphoreSlim? _leaseGate;
    private readonly object _sharedRunLock = new();

    // CPU inference is thread-safe on a single session and already uses multiple cores
    // internally. GPU sessions are leased exclusively, which keeps DirectML calls safe
    // when the execution provider is not designed for concurrent Run calls.
    private readonly bool _shareSingleSession;

    private bool _disposed;

    private OnnxTileUpscaler(
        TileSession[] sessions,
        bool usesGpu,
        bool requestedGpu,
        int requestedWorkers,
        string modeDescription,
        bool shareSingleSession)
    {
        _sessions = sessions;
        _shareSingleSession = shareSingleSession;
        UsesGpu = usesGpu;
        RequestedGpu = requestedGpu;
        RequestedWorkers = requestedWorkers;
        ModeDescription = modeDescription;

        if (!shareSingleSession)
        {
            _idleSessions = new ConcurrentBag<TileSession>(sessions);
            _leaseGate = new SemaphoreSlim(sessions.Length, sessions.Length);
        }
        else
        {
            _idleSessions = new ConcurrentBag<TileSession>();
        }
    }

    /// <summary>Gets a value indicating whether the active sessions use the DirectML execution provider.</summary>
    public bool UsesGpu { get; }

    /// <summary>Gets a value indicating whether the caller asked for a GPU session.</summary>
    public bool RequestedGpu { get; }

    /// <summary>Gets the worker count the pool was created for.</summary>
    public int RequestedWorkers { get; }

    /// <summary>Gets the number of inference sessions in the pool.</summary>
    public int SessionCount => _sessions.Length;

    /// <summary>Gets a human-readable description of the active execution provider.</summary>
    public string ModeDescription { get; }

    /// <summary>Gets the ONNX Runtime assembly version used for logging.</summary>
    public static string RuntimeVersion =>
        typeof(InferenceSession).Assembly.GetName().Version?.ToString(3) ?? "unknown";

    /// <summary>
    /// Creates a session pool, preferring DirectML when requested and falling back to CPU if the
    /// GPU pool cannot be created or warmed up.
    /// </summary>
    public static OnnxTileUpscaler Create(
        bool useGpu,
        int workers,
        Action<string>? log,
        int deviceId = 0)
    {
        if (workers < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(workers), workers, "Workers must be positive.");
        }

        // Load and verify the embedded model once for the process; every session in every
        // pool uses the same immutable bytes.
        byte[] modelBytes = LoadModelBytes();

        if (useGpu)
        {
            OnnxTileUpscaler? gpu = TryCreateGpuPool(modelBytes, workers, log, deviceId);
            if (gpu is not null)
            {
                return gpu;
            }
        }

        return CreateCpuSession(modelBytes, useGpu, workers, log, deviceId);
    }

    /// <summary>
    /// Creates one CPU session shared by all workers. Concurrent Run calls on a CPU session are
    /// memory-safe but not bitwise reproducible in this ORT build, so Run is serialized. All
    /// non-inference tile work still overlaps across workers.
    /// </summary>
    private static OnnxTileUpscaler CreateCpuSession(
        byte[] modelBytes,
        bool requestedGpu,
        int requestedWorkers,
        Action<string>? log,
        int deviceId)
    {
        var cpuTileSession = new TileSession(
            CreateSession(modelBytes, useDml: false, deviceId));

        try
        {
            TimeSpan warmup = cpuTileSession.Warmup();
            var cpu = new OnnxTileUpscaler(
                new[] { cpuTileSession },
                usesGpu: false,
                requestedGpu: requestedGpu,
                requestedWorkers: requestedWorkers,
                "CPU",
                shareSingleSession: true);

            log?.Invoke(
                $"ONNX Runtime {RuntimeVersion}: Real-ESRGAN x4plus ready on CPU " +
                $"(shared session, serialized inference, " +
                $"warmup {warmup.TotalMilliseconds:0} ms).");
            return cpu;
        }
        catch
        {
            cpuTileSession.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates one session that permits concurrent Run calls. Used only by the DirectML
    /// concurrency probe; normal runs always lease GPU sessions exclusively.
    /// </summary>
    internal static OnnxTileUpscaler CreateSingleSessionForProbe(
        bool useGpu,
        Action<string>? log = null,
        int deviceId = 0)
    {
        byte[] modelBytes = LoadModelBytes();
        var tileSession = new TileSession(CreateSession(modelBytes, useDml: useGpu, deviceId));
        try
        {
            TimeSpan warmup = tileSession.Warmup();
            log?.Invoke(
                $"Probe session ready on {(useGpu ? "GPU" : "CPU")} " +
                $"(warmup {warmup.TotalMilliseconds:0} ms).");

            return new OnnxTileUpscaler(
                new[] { tileSession },
                usesGpu: useGpu,
                requestedGpu: useGpu,
                requestedWorkers: 1,
                useGpu ? $"GPU (DirectML, device {deviceId})" : "CPU",
                shareSingleSession: true);
        }
        catch
        {
            tileSession.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs one tile with caller-owned buffers. Safe for concurrent calls.
    /// </summary>
    public void RunTile(float[] input, float[] output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (input.Length != InputElements)
        {
            throw new ArgumentException($"Input must have {InputElements} elements.", nameof(input));
        }

        if (output.Length != OutputElements)
        {
            throw new ArgumentException($"Output must have {OutputElements} elements.", nameof(output));
        }

        if (_shareSingleSession)
        {
            if (UsesGpu)
            {
                _sessions[0].RunTile(input, output);
            }
            else
            {
                // Concurrent Run calls on one CPU session are memory-safe but can produce
                // rare floating-point differences depending on internal thread partitioning.
                // Serialize native CPU inference so worker-count changes cannot change bytes.
                lock (_sharedRunLock)
                {
                    _sessions[0].RunTile(input, output);
                }
            }

            return;
        }

        SemaphoreSlim gate = _leaseGate!;
        gate.Wait();
        if (!_idleSessions.TryTake(out TileSession? session))
        {
            gate.Release();
            throw new InvalidOperationException("The inference session pool is temporarily empty.");
        }

        try
        {
            session.RunTile(input, output);
        }
        finally
        {
            _idleSessions.Add(session);
            gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (!_shareSingleSession && _leaseGate is not null)
        {
            // Acquiring every permit waits for in-flight GPU inference to finish before
            // native sessions are released.
            for (int i = 0; i < _sessions.Length; i++)
            {
                _leaseGate.Wait();
            }

            foreach (TileSession session in _sessions)
            {
                session.Dispose();
            }

            _leaseGate.Dispose();
            return;
        }

        foreach (TileSession session in _sessions)
        {
            session.Dispose();
        }
    }

    private static OnnxTileUpscaler? TryCreateGpuPool(
        byte[] modelBytes,
        int workers,
        Action<string>? log,
        int deviceId)
    {
        int maxSessions = Math.Min(workers, WorkerCount.MaxGpuSessions);
        string mode = $"GPU (DirectML, device {deviceId})";
        string lastError = "unknown error";

        // A DirectML pool is only viable when every session can be created and warmed.
        // Degrade 3 -> 2 -> 1 instead of running a partially initialized pool, and fall
        // back to the CPU when even one session cannot be prepared.
        for (int target = maxSessions; target >= 1; target--)
        {
            var sessions = new List<TileSession>(target);
            TimeSpan totalWarmup = TimeSpan.Zero;

            try
            {
                for (int index = 0; index < target; index++)
                {
                    var session = new TileSession(
                        CreateSession(modelBytes, useDml: true, deviceId));
                    sessions.Add(session);
                    totalWarmup += session.Warmup();
                }

                var gpu = new OnnxTileUpscaler(
                    sessions.ToArray(),
                    usesGpu: true,
                    requestedGpu: true,
                    requestedWorkers: workers,
                    mode,
                    shareSingleSession: false);

                if (target < maxSessions)
                {
                    log?.Invoke(
                        $"DirectML pool reduced from {maxSessions} to {target} session(s) " +
                        "because a larger pool could not be created and warmed.");
                }

                log?.Invoke(
                    $"ONNX Runtime {RuntimeVersion}: Real-ESRGAN x4plus ready on {mode} " +
                    $"with {gpu.SessionCount} session(s) " +
                    $"(warmup {totalWarmup.TotalMilliseconds:0} ms total).");
                return gpu;
            }
            catch (Exception ex)
            {
                lastError = FlattenMessages(ex);

                foreach (TileSession session in sessions)
                {
                    session.Dispose();
                }

                log?.Invoke(target > 1
                    ? $"DirectML pool with {target} session(s) failed: {lastError}. " +
                      $"Retrying with {target - 1} session(s)."
                    : $"DirectML pool with 1 session failed: {lastError}. Falling back to CPU.");
            }
        }

        log?.Invoke(
            $"GPU requested, but DirectML is unavailable: {lastError}. " +
            "Continuing on CPU.");
        return null;
    }

    private static InferenceSession CreateSession(byte[] modelBytes, bool useDml, int deviceId)
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
        };

        try
        {
            if (useDml)
            {
                options.AppendExecutionProvider_DML(deviceId);
            }

            var session = new InferenceSession(modelBytes, options);

            if (!session.InputMetadata.TryGetValue(InputName, out NodeMetadata? inputMetadata) ||
                inputMetadata.Dimensions.Length != 4 ||
                inputMetadata.Dimensions[1] != 3)
            {
                session.Dispose();
                throw new InvalidOperationException(
                    "The embedded model does not expose the expected 'input' tensor [1,3,H,W].");
            }

            return session;
        }
        finally
        {
            options.Dispose();
        }
    }

    private static byte[] LoadModelBytes() => CachedModelBytes.Value;

    private static byte[] LoadModelBytesCore()
    {
        using Stream? stream = typeof(OnnxTileUpscaler).Assembly
            .GetManifestResourceStream(ModelResourceName);

        if (stream is null)
        {
            throw new InvalidOperationException(
                $"Embedded model resource '{ModelResourceName}' was not found.");
        }

        if (stream.Length != ModelSourceBytes)
        {
            throw new InvalidOperationException(
                $"Embedded model resource has {stream.Length} bytes; expected exactly {ModelSourceBytes}.");
        }

        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static string FlattenMessages(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (!string.IsNullOrWhiteSpace(current.Message) &&
                !messages.Contains(current.Message, StringComparer.Ordinal))
            {
                messages.Add(current.Message.Trim());
            }
        }

        return string.Join(" -> ", messages);
    }

    /// <summary>
    /// One native inference session. It holds no tile buffers.
    /// </summary>
    private sealed class TileSession : IDisposable
    {
        private readonly InferenceSession _session;
        private bool _disposed;

        public TileSession(InferenceSession session)
        {
            _session = session;
        }

        public TimeSpan Warmup()
        {
            var input = new float[InputElements];
            var output = new float[OutputElements];
            var stopwatch = Stopwatch.StartNew();
            RunTile(input, output);
            stopwatch.Stop();
            return stopwatch.Elapsed;
        }

        public void RunTile(float[] input, float[] output)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var inputTensor = new DenseTensor<float>(
                new Memory<float>(input),
                new[] { 1, 3, TileMath.ModelTileSize, TileMath.ModelTileSize });

            NamedOnnxValue inputValue = NamedOnnxValue.CreateFromTensor(InputName, inputTensor);
            using var results = _session.Run(new[] { inputValue });

            if (results.Count != 1)
            {
                throw new InvalidOperationException(
                    $"Model returned {results.Count} outputs; expected exactly one '{OutputName}' output.");
            }

            Tensor<float> tensor = results[0].AsTensor<float>();
            if (tensor.Length != OutputElements)
            {
                throw new InvalidOperationException(
                    $"Model output has {tensor.Length} elements; expected {OutputElements} " +
                    $"([1,3,{TileMath.ModelOutputSize},{TileMath.ModelOutputSize}]).");
            }

            if (tensor is DenseTensor<float> dense)
            {
                dense.Buffer.Span.CopyTo(output);
                return;
            }

            for (int i = 0; i < output.Length; i++)
            {
                output[i] = tensor.GetValue(i);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _session.Dispose();
        }
    }
}
