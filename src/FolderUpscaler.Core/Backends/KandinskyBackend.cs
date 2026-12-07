using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace FolderUpscaler.Core.Backends;

/// <summary>
/// Kandinsky ImageSR 2.0 backend. Talks HTTP to a local Python sidecar, spawning and supervising
/// the child process unless an already-running sidecar URL is configured.
/// </summary>
internal sealed class KandinskyBackend : IUpscaleBackend
{
    internal const string DisplayNameValue = "Kandinsky ImageSR 2.0";

    private const string PythonEnv = "FOLDERUPSCALER_KANDINSKY_PYTHON";
    private const string ScriptEnv = "FOLDERUPSCALER_KANDINSKY_SCRIPT";
    private const string ModelEnv = "FOLDERUPSCALER_KANDINSKY_MODEL";
    private const string GgufEnv = "FOLDERUPSCALER_KANDINSKY_GGUF";
    private const string UrlEnv = "FOLDERUPSCALER_KANDINSKY_URL";

    private const int StderrTailCharacters = 8000;

    // pipeline.py DEFAULT_TIMESTEPS[1], i.e. CREATIVITY_TIMESTEPS[1][4] in the demo app.
    private const double DefaultOneStepTimestep = 0.05;

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FirstCallTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);

    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim _pipelineGate = new(1, 1);
    private readonly object _warmGate = new();
    private readonly object _stderrSync = new();
    private readonly StringBuilder _stderr = new();

    private Process? _process;
    private bool _ownsProcess;
    private string? _baseUrl;
    private bool _warm;
    private bool _firstCall = true;
    private bool _disposed;
    private int _creativity = 4;
    private string? _variantLabel;

    public string DisplayName => DisplayNameValue;

    public int NativeScale => 4;

    public bool UsesGpu { get; private set; }

    public string ModeDescription { get; private set; } = "CPU";

    public int MaxConcurrency => 1;

    /// <summary>
    /// Gets or sets the calibrated creativity level (0..8) forwarded to the sidecar.
    /// Only used by Kandinsky.
    /// </summary>
    public int Creativity
    {
        get => Volatile.Read(ref _creativity);
        set
        {
            if (value is < 0 or > 8)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    value,
                    "Creativity must be between 0 and 8.");
            }

            Volatile.Write(ref _creativity, value);
        }
    }

    /// <summary>
    /// Attaches to <see cref="UrlEnv"/> when set, otherwise starts the sidecar and waits for its
    /// READY line. Safe to call more than once; only the first call does work.
    /// </summary>
    public void Warmup(IProgress<string>? log)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_warmGate)
        {
            if (_warm)
            {
                return;
            }

            string? attachUrl = ReadEnv(UrlEnv);
            if (!string.IsNullOrWhiteSpace(attachUrl))
            {
                _baseUrl = TrimBaseUrl(attachUrl);
                _ownsProcess = false;
                log?.Report($"{DisplayName}: attaching to the sidecar at {_baseUrl}.");
            }
            else
            {
                StartSidecar(log);
            }

            try
            {
                using JsonDocument health = GetHealthDocument();
                ApplyHealth(health.RootElement);
                _warm = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (_ownsProcess)
                {
                    StopProcess();
                }

                throw new InvalidOperationException(
                    $"The {DisplayName} sidecar at {_baseUrl} did not become healthy: " +
                    $"{ex.GetBaseException().Message}{StderrHint()}",
                    ex);
            }

            log?.Report(
                $"{DisplayName}{VariantSuffix()} ready on {ModeDescription} at {_baseUrl}" +
                $"{(_ownsProcess ? string.Empty : " (attached)")}.");
        }
    }

    public Image<Rgba32> Upscale(Image<Rgba32> source, int targetScale, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(source);

        if (!_warm)
        {
            throw new InvalidOperationException(
                $"{DisplayName} must be warmed up before the first upscale.");
        }

        if (targetScale is not (1 or 2 or 3 or 4))
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetScale),
                targetScale,
                "Target scale must be 1, 2, 3, or 4.");
        }

        // The sidecar exposes 1x/2x/4x. Scale 3 is produced by requesting 4x and resampling in
        // managed code so the dimension contract stays exact.
        int requestScale = targetScale == 3 ? 4 : targetScale;

        ct.ThrowIfCancellationRequested();
        _pipelineGate.Wait(ct);
        try
        {
            ct.ThrowIfCancellationRequested();

            byte[] png = EncodePng(source);
            byte[] payload = SendUpscale(png, requestScale, Creativity, ct);

            Image<Rgba32> image;
            using (var stream = new MemoryStream(payload, writable: false))
            {
                image = Image.Load<Rgba32>(stream);
            }

            int expectedWidth;
            int expectedHeight;
            try
            {
                expectedWidth = checked(source.Width * requestScale);
                expectedHeight = checked(source.Height * requestScale);
            }
            catch (OverflowException)
            {
                image.Dispose();
                throw new InvalidOperationException(
                    $"Image dimensions {source.Width}x{source.Height} cannot be scaled by " +
                    $"{requestScale} without overflowing.");
            }

            if (image.Width != expectedWidth || image.Height != expectedHeight)
            {
                (int actualWidth, int actualHeight) = (image.Width, image.Height);
                image.Dispose();
                throw new InvalidOperationException(
                    $"The {DisplayName} sidecar returned {actualWidth}x{actualHeight}, " +
                    $"but {expectedWidth}x{expectedHeight} was expected for a {requestScale}x upscale.");
            }

            if (targetScale == 3)
            {
                image.Mutate(context => context.Resize(
                    checked(source.Width * 3),
                    checked(source.Height * 3),
                    KnownResamplers.Lanczos3));
            }

            _firstCall = false;
            return image;
        }
        finally
        {
            _pipelineGate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_ownsProcess)
        {
            StopProcess();
        }

        _http.Dispose();
        _pipelineGate.Dispose();
    }

    private void StartSidecar(IProgress<string>? log)
    {
        string script = ResolveScriptPath();
        string python = ResolvePythonPath();
        string? model = ResolveModelPath(script, log);
        string? gguf = ResolveGgufPath(log);

        var startInfo = new ProcessStartInfo
        {
            FileName = python,
            WorkingDirectory = Path.GetDirectoryName(script) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        startInfo.ArgumentList.Add(script);
        startInfo.ArgumentList.Add("--host");
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add("0");
        if (!string.IsNullOrWhiteSpace(model))
        {
            startInfo.ArgumentList.Add("--model");
            startInfo.ArgumentList.Add(model);
        }

        if (gguf is not null)
        {
            startInfo.ArgumentList.Add("--gguf");
            startInfo.ArgumentList.Add(gguf);
        }

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stdoutSync = new object();
        int port = 0;
        string? startupError = null;

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, args) =>
        {
            string? line = args.Data?.Trim();
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            if (line.StartsWith("PORT=", StringComparison.Ordinal))
            {
                if (int.TryParse(line.AsSpan("PORT=".Length), out int parsed))
                {
                    lock (stdoutSync)
                    {
                        port = parsed;
                    }
                }
            }
            else if (line.StartsWith("READY=", StringComparison.Ordinal))
            {
                ready.TrySetResult();
            }
            else if (line.StartsWith("ERROR=", StringComparison.Ordinal))
            {
                lock (stdoutSync)
                {
                    startupError = line["ERROR=".Length..];
                }
            }
        };

        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                AppendStderr(args.Data);
            }
        };

        process.Exited += (_, _) => exited.TrySetResult();

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new InvalidOperationException(
                $"Failed to start the {DisplayName} sidecar with '{python}'. " +
                $"Set {PythonEnv} to a Python interpreter that has the sidecar dependencies " +
                $"installed. {ex.GetBaseException().Message}",
                ex);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        Task completed = Task.WhenAny(ready.Task, exited.Task, Task.Delay(StartupTimeout))
            .GetAwaiter()
            .GetResult();

        if (completed != ready.Task)
        {
            string reason = startupError
                ?? (completed == exited.Task
                    ? $"the process exited with code {SafeExitCode(process)} before printing READY."
                    : $"startup timed out after {StartupTimeout.TotalMinutes:0} minutes.");

            TryKill(process);
            process.Dispose();
            throw new InvalidOperationException(
                $"The {DisplayName} sidecar failed to start: {reason}{StderrHint()}");
        }

        int resolvedPort;
        lock (stdoutSync)
        {
            resolvedPort = port;
        }

        if (resolvedPort <= 0)
        {
            TryKill(process);
            process.Dispose();
            throw new InvalidOperationException(
                $"The {DisplayName} sidecar printed READY without a usable PORT line.{StderrHint()}");
        }

        _process = process;
        _ownsProcess = true;
        _baseUrl = $"http://127.0.0.1:{resolvedPort}";
        log?.Report($"{DisplayName}: started the sidecar with '{python}' on {_baseUrl}.");
    }

    private byte[] SendUpscale(byte[] png, int scale, int creativity, CancellationToken ct)
    {
        try
        {
            try
            {
                return PostUpscale(png, scale, creativity, ct);
            }
            catch (Exception ex) when (IsRecoverable(ex) && IsSidecarAlive() && !ct.IsCancellationRequested)
            {
                // One retry: an idle keep-alive connection may have been dropped by the sidecar
                // while the model was busy. The request is a pure function, so retrying is safe.
                return PostUpscale(png, scale, creativity, ct);
            }
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            string state = IsSidecarAlive()
                ? "The sidecar process is still running; retry the file."
                : "The sidecar died; restart the application to start a new sidecar.";
            throw new InvalidOperationException(
                $"Could not reach the {DisplayName} sidecar at {_baseUrl}. {state} " +
                $"{ex.GetBaseException().Message}{StderrHint()}",
                ex);
        }
    }

    private byte[] PostUpscale(byte[] png, int scale, int creativity, CancellationToken ct)
    {
        TimeSpan timeout = _firstCall ? FirstCallTimeout : CallTimeout;
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutSource.Token);
        CancellationToken token = linkedSource.Token;

        string url = $"{_baseUrl}/upscale?scale={scale}&creativity={creativity}";
        try
        {
            using var content = new ByteArrayContent(png);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");

            using HttpResponseMessage response = _http
                .PostAsync(url, content, token)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();

            if (!response.IsSuccessStatusCode)
            {
                string body = SafeReadBody(response, token);
                throw new InvalidOperationException(
                    $"The {DisplayName} sidecar returned HTTP {(int)response.StatusCode} " +
                    $"for scale {scale}: {Truncate(body)}");
            }

            return response.Content
                .ReadAsByteArrayAsync(token)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"The {DisplayName} sidecar did not answer /upscale within " +
                $"{timeout.TotalMinutes:0} minutes. The model may still be compiling; retry the run.");
        }
    }

    private JsonDocument GetHealthDocument()
    {
        using var timeoutSource = new CancellationTokenSource(HealthTimeout);
        using HttpResponseMessage response = _http
            .GetAsync($"{_baseUrl}/health", timeoutSource.Token)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();

        string body = response.Content
            .ReadAsStringAsync(timeoutSource.Token)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GET /health returned HTTP {(int)response.StatusCode}: {Truncate(body)}");
        }

        return JsonDocument.Parse(body);
    }

    private void ApplyHealth(JsonElement root)
    {
        string? device = GetString(root, "device");
        string? gpu = GetString(root, "gpu");

        UsesGpu = device is not null &&
                  (device.Contains("cuda", StringComparison.OrdinalIgnoreCase) ||
                   device.Contains("gpu", StringComparison.OrdinalIgnoreCase));

        ModeDescription = UsesGpu
            ? (string.IsNullOrWhiteSpace(gpu) ? "CUDA" : $"CUDA · {gpu.Trim()}")
            : "CPU";

        string? status = GetString(root, "status");
        if (status is not null && status.Equals("error", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The sidecar reported status 'error'.");
        }

        // Only surface the variant label for GGUF, so BF16 log lines stay unchanged.
        string? variant = GetString(root, "variant");
        _variantLabel = variant?.Trim().ToLowerInvariant() switch
        {
            "gguf-q8" => "GGUF Q8_0",
            _ => null,
        };
    }

    private string VariantSuffix() => _variantLabel is null ? string.Empty : $" ({_variantLabel})";

    private void StopProcess()
    {
        Process? process = _process;
        _process = null;
        _ownsProcess = false;

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited && _baseUrl is not null)
            {
                using var timeoutSource = new CancellationTokenSource(ShutdownTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/shutdown");
                using HttpResponseMessage response = _http
                    .SendAsync(request, timeoutSource.Token)
                    .ConfigureAwait(false)
                    .GetAwaiter()
                    .GetResult();
            }
        }
        catch
        {
            // Best effort: the process is killed below anyway.
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch
        {
            // Best effort during shutdown.
        }

        process.Dispose();
    }

    private void AppendStderr(string line)
    {
        lock (_stderrSync)
        {
            _stderr.AppendLine(line);
            if (_stderr.Length > StderrTailCharacters)
            {
                _stderr.Remove(0, _stderr.Length - StderrTailCharacters);
            }
        }
    }

    private string StderrHint()
    {
        string tail;
        lock (_stderrSync)
        {
            tail = _stderr.ToString().Trim();
        }

        if (tail.Length == 0)
        {
            return string.Empty;
        }

        string[] lines = tail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length > 12)
        {
            lines = lines[^12..];
        }

        return " Sidecar stderr: " + string.Join(" | ", lines);
    }

    private bool IsSidecarAlive()
    {
        if (_ownsProcess)
        {
            return _process is { HasExited: false };
        }

        // Attached sidecars cannot be observed reliably; assume the caller manages its lifetime.
        return _warm;
    }

    private static bool IsRecoverable(Exception exception) =>
        exception is HttpRequestException or IOException;

    private static byte[] EncodePng(Image<Rgba32> source)
    {
        using var stream = new MemoryStream();
        source.Save(stream, new PngEncoder());
        return stream.ToArray();
    }

    private static string? ReadEnv(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string TrimBaseUrl(string url) => url.Trim().TrimEnd('/');

    private static string? GetString(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string SafeReadBody(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return response.Content
                .ReadAsStringAsync(ct)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string Truncate(string value) =>
        value.Length <= 400 ? value.Trim() : value[..400].Trim() + "...";

    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch
        {
            return -1;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Best effort during startup failure.
        }
    }

    private static string ResolveScriptPath()
    {
        string? configured = ReadEnv(ScriptEnv);
        if (configured is not null)
        {
            string path = Environment.ExpandEnvironmentVariables(configured);
            if (File.Exists(path))
            {
                return Path.GetFullPath(path);
            }

            throw new InvalidOperationException(
                $"Kandinsky sidecar script not found at '{path}'. " +
                $"Set {ScriptEnv} to an existing 'server.py', or install the sidecar under " +
                "'sidecar\\server.py' next to the application.");
        }

        string? directory = AppContext.BaseDirectory;
        for (int level = 0; level <= 6 && !string.IsNullOrEmpty(directory); level++)
        {
            string candidate = Path.Combine(directory, "sidecar", "server.py");
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            directory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory));
        }

        throw new InvalidOperationException(
            "Kandinsky sidecar script 'sidecar\\server.py' was not found next to the " +
            $"application or up to six parent folders above '{AppContext.BaseDirectory}'. " +
            $"Set {ScriptEnv} to the sidecar's server.py.");
    }

    private static string ResolvePythonPath()
    {
        string? configured = ReadEnv(PythonEnv);
        if (configured is not null)
        {
            string path = Environment.ExpandEnvironmentVariables(configured);
            bool looksLikePath =
                Path.IsPathRooted(path) ||
                path.Contains(Path.DirectorySeparatorChar) ||
                path.Contains(Path.AltDirectorySeparatorChar);

            if (looksLikePath && !File.Exists(path))
            {
                throw new InvalidOperationException(
                    $"Kandinsky sidecar python not found at '{path}'. " +
                    $"Set {PythonEnv} to an existing Python interpreter.");
            }

            return path;
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            string candidate = Path.Combine(
                localAppData,
                "FolderUpscaler",
                "kandinsky-venv",
                "Scripts",
                "python.exe");

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "python";
    }

    /// <summary>
    /// Resolves the optional Q8_0 GGUF transformer override. Absent or unusable values fall
    /// back to the regular BF16 bundle without failing the run.
    /// </summary>
    private static string? ResolveGgufPath(IProgress<string>? log)
    {
        string? configured = ReadEnv(GgufEnv);
        if (configured is null)
        {
            return null;
        }

        string path = Environment.ExpandEnvironmentVariables(configured);
        if (File.Exists(path))
        {
            log?.Report(
                $"{DisplayNameValue}: using the GGUF Q8_0 transformer at {path} (from {GgufEnv}).");
            return Path.GetFullPath(path);
        }

        log?.Report(
            $"{DisplayNameValue}: {GgufEnv} points at '{path}', which is not a file; " +
            "using the BF16 transformer.");
        return null;
    }

    /// <summary>
    /// Finds a usable model bundle: the environment override, the bootstrap location under
    /// %LOCALAPPDATA%, then the development copy next to the sidecar. Returns null when none of
    /// them is a real bundle so the sidecar can run its own <c>snapshot_download</c>.
    /// </summary>
    private static string? ResolveModelPath(string scriptPath, IProgress<string>? log)
    {
        string? configured = ReadEnv(ModelEnv);
        if (configured is not null)
        {
            string expanded = Environment.ExpandEnvironmentVariables(configured);
            string? configuredBundle = FindModelBundle(expanded);
            if (configuredBundle is not null)
            {
                log?.Report(
                    $"{DisplayNameValue}: using the model bundle at {configuredBundle} (from {ModelEnv}).");
                return configuredBundle;
            }

            log?.Report(
                $"{DisplayNameValue}: {ModelEnv} points at '{expanded}', which is not a usable model " +
                "bundle (model_index.json and transformer/config.json are required); ignoring it.");
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            // sidecar\bootstrap.ps1 downloads the bundle here with snapshot_download(local_dir=...),
            // so model_index.json sits directly in this folder.
            string candidate = Path.Combine(
                localAppData,
                "FolderUpscaler",
                "models",
                "kandinsky-imagesr");

            string? bundle = FindModelBundle(candidate);
            if (bundle is not null)
            {
                log?.Report($"{DisplayNameValue}: using the model bundle at {bundle}.");
                return bundle;
            }
        }

        string? sidecarDirectory = Path.GetDirectoryName(scriptPath);
        if (!string.IsNullOrEmpty(sidecarDirectory))
        {
            string candidate = Path.Combine(sidecarDirectory, "models", "kandinsky-imagesr");
            string? bundle = FindModelBundle(candidate);
            if (bundle is not null)
            {
                log?.Report($"{DisplayNameValue}: using the model bundle at {bundle}.");
                return bundle;
            }
        }

        log?.Report(
            $"{DisplayNameValue}: no local model bundle was found; the sidecar will download it on first use.");
        return null;
    }

    /// <summary>
    /// Accepts <paramref name="candidate"/> itself or one immediate subdirectory that holds the
    /// bundle, mirroring the demo app's layout tolerance. More than one nested bundle is
    /// ambiguous, so nothing is returned in that case.
    /// </summary>
    private static string? FindModelBundle(string candidate)
    {
        if (IsModelBundle(candidate))
        {
            return candidate;
        }

        if (!Directory.Exists(candidate))
        {
            return null;
        }

        string? nested = null;
        foreach (string directory in Directory.EnumerateDirectories(candidate))
        {
            if (!IsModelBundle(directory))
            {
                continue;
            }

            if (nested is not null)
            {
                return null;
            }

            nested = directory;
        }

        return nested;
    }

    /// <summary>
    /// Mirrors the demo app's <c>model_path()</c> predicate: a baked transformer config plus the
    /// 1x factor at the default one-step timestep. An incomplete or unreadable bundle is
    /// rejected instead of being handed to the sidecar.
    /// </summary>
    private static bool IsModelBundle(string directory)
    {
        string indexFile = Path.Combine(directory, "model_index.json");
        string transformerFile = Path.Combine(directory, "transformer", "config.json");
        if (!File.Exists(indexFile) || !File.Exists(transformerFile))
        {
            return false;
        }

        try
        {
            using JsonDocument index = JsonDocument.Parse(File.ReadAllText(indexFile));
            using JsonDocument transformer = JsonDocument.Parse(File.ReadAllText(transformerFile));

            return IsTruthy(transformer.RootElement, "baked_visual_modulation") &&
                   HasUpscaleFactorOne(index.RootElement) &&
                   HasDefaultOneStepTimestep(index.RootElement);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsTruthy(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement value) &&
        (value.ValueKind == JsonValueKind.True ||
         (value.ValueKind == JsonValueKind.Number &&
          value.TryGetDouble(out double number) &&
          number != 0) ||
         (value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(value.GetString())));

    private static bool HasUpscaleFactorOne(JsonElement index) =>
        index.TryGetProperty("upscale_factors", out JsonElement factors) &&
        factors.ValueKind == JsonValueKind.Array &&
        factors.EnumerateArray().Any(
            factor => factor.ValueKind == JsonValueKind.Number &&
                      factor.TryGetDouble(out double value) &&
                      value == 1);

    private static bool HasDefaultOneStepTimestep(JsonElement index) =>
        index.TryGetProperty("one_step_t_by_factor", out JsonElement timesteps) &&
        timesteps.ValueKind == JsonValueKind.Object &&
        timesteps.TryGetProperty("1", out JsonElement timestep) &&
        timestep.ValueKind == JsonValueKind.Number &&
        timestep.TryGetDouble(out double value) &&
        Math.Abs(value - DefaultOneStepTimestep) < 1e-9;
}
