using System.Globalization;
using System.Text;
using FolderUpscaler.Core;
using FolderUpscaler.Core.Backends;

namespace FolderUpscaler.Cli;

internal static class CliRunner
{
    private const int ExitSuccess = 0;
    private const int ExitFileFailures = 1;
    private const int ExitBadArguments = 2;
    private const int ExitCancelled = 3;
    private const int MaxWorkers = 64;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (!TryParse(args, out CliOptions options, out string? parseError))
        {
            error.WriteLine(parseError);
            error.WriteLine();
            WriteHelp(error);
            return ExitBadArguments;
        }

        if (options.ShowHelp)
        {
            WriteHelp(output);
            return ExitSuccess;
        }

        if (options.ShowVersion)
        {
            output.WriteLine($"{AppInfo.Title} {AppInfo.Version} (win-x64)");
            return ExitSuccess;
        }

        if (options.CreativitySpecified && options.Backend == BackendKind.Esrgan)
        {
            output.WriteLine(
                $"Warning: --creativity {options.Creativity} is ignored for the Real-ESRGAN backend.");
        }

        if (string.IsNullOrWhiteSpace(options.Input) || string.IsNullOrWhiteSpace(options.Output))
        {
            error.WriteLine("Both --input and --output are required.");
            error.WriteLine();
            WriteHelp(error);
            return ExitBadArguments;
        }

        string inputPath;
        string outputPath;
        try
        {
            inputPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Input));
            outputPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Output));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error.WriteLine($"Invalid path: {ex.Message}");
            return ExitBadArguments;
        }

        if (!Directory.Exists(inputPath))
        {
            error.WriteLine($"Input folder does not exist: {inputPath}");
            return ExitBadArguments;
        }

        if (File.Exists(outputPath))
        {
            error.WriteLine($"Output path points to a file, not a folder: {outputPath}");
            return ExitBadArguments;
        }

        if (string.Equals(inputPath, outputPath, StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("Output folder must be different from the input folder.");
            return ExitBadArguments;
        }

        try
        {
            Directory.CreateDirectory(outputPath);
        }
        catch (Exception ex)
        {
            error.WriteLine($"Cannot create the output folder '{outputPath}': {ex.Message}");
            return ExitBadArguments;
        }

        StreamWriter? logWriter = null;
        string? logPath = null;
        if (!string.IsNullOrWhiteSpace(options.LogPath))
        {
            try
            {
                logPath = Path.GetFullPath(options.LogPath);
                string? logDirectory = Path.GetDirectoryName(logPath);
                if (string.IsNullOrEmpty(logDirectory))
                {
                    throw new InvalidOperationException("The log path has no directory.");
                }

                Directory.CreateDirectory(logDirectory);
                logWriter = new StreamWriter(
                    logPath,
                    append: false,
                    encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true,
                };
            }
            catch (Exception ex)
            {
                error.WriteLine($"Cannot open the log file '{options.LogPath}': {ex.Message}");
                logWriter?.Dispose();
                return ExitBadArguments;
            }
        }

        using var sink = new OutputSink(output, logWriter);
        using var cancellation = new CancellationTokenSource();

        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            sink.WriteLine("Cancellation requested; finishing up safely...");
            cancellation.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;
        try
        {
            sink.WriteLine($"{AppInfo.Title} {AppInfo.Version}");
            sink.WriteLine($"Input:          {inputPath}");
            sink.WriteLine($"Output:         {outputPath}");
            sink.WriteLine(
                $"Scale:          {(options.DownscaleToOriginal
                    ? "1x (downscale to original resolution)"
                    : $"{options.Scale}x")}");
            sink.WriteLine($"Workers:        {DescribeWorkers(options.Workers)}");
            sink.WriteLine($"Device:         {DescribeDevice(options)}");
            sink.WriteLine($"Existing files: {(options.SkipExisting ? "skip" : "overwrite")}");
            if (!string.IsNullOrEmpty(options.RenamePattern))
            {
                sink.WriteLine(
                    $"Rename:         /{options.RenamePattern}/ -> \"{options.RenameReplacement}\"");
            }

            string modelLine = AppInfo.BackendDisplayName(options.Backend) +
                (options.Backend == BackendKind.Kandinsky ? " (sidecar)" : " (embedded)");
            if (options.Backend == BackendKind.Kandinsky)
            {
                modelLine += $", creativity {options.Creativity}";
            }

            sink.WriteLine($"Model:          {modelLine}");
            if (logPath is not null)
            {
                sink.WriteLine($"Log file:       {logPath}");
            }

            sink.WriteLine(string.Empty);

            using var engine = new FolderUpscalerEngine();
            var request = new BatchRequest
            {
                InputFolder = inputPath,
                OutputFolder = outputPath,
                Scale = options.Scale,
                DownscaleToOriginal = options.DownscaleToOriginal,
                UseGpu = options.UseGpu,
                SkipExisting = options.SkipExisting,
                Workers = options.Workers,
                FileNamePattern = options.RenamePattern,
                FileNameReplacement = options.RenameReplacement,
                Backend = options.Backend,
                Creativity = options.Creativity,
            };

            var log = new InlineProgress<string>(sink.WriteEngineLog);
            BatchResult result = await engine
                .UpscaleFolderAsync(request, progress: null, log: log, cancellation.Token)
                .ConfigureAwait(false);

            WriteSummary(sink, result, options, outputPath);
            sink.Flush();

            if (result.Cancelled)
            {
                return ExitCancelled;
            }

            return result.FailedFiles > 0 ? ExitFileFailures : ExitSuccess;
        }
        catch (Exception ex)
        {
            Exception root = ex.GetBaseException();
            string message = string.IsNullOrWhiteSpace(root.Message)
                ? root.GetType().Name
                : root.Message.Trim();
            sink.WriteLine($"ERROR {message}");
            sink.Flush();
            error.WriteLine($"Upscaling failed: {message}");
            return ExitBadArguments;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static void WriteSummary(
        OutputSink sink,
        BatchResult result,
        CliOptions options,
        string outputPath)
    {
        string mode;
        if (result.UsedGpu)
        {
            mode = result.Backend == BackendKind.Kandinsky
                ? "CUDA via sidecar"
                : "GPU (DirectML)";
        }
        else if (result.ProcessedFiles + result.FailedFiles > 0)
        {
            mode = result.Backend == BackendKind.Kandinsky
                ? "CPU via sidecar"
                : options.UseGpu ? "CPU (GPU unavailable - see log)" : "CPU";
        }
        else
        {
            mode = "Not loaded (no work)";
        }

        string outcome;
        if (result.Cancelled)
        {
            outcome = "cancelled";
        }
        else if (result.FailedFiles > 0)
        {
            outcome = "completed with failures";
        }
        else if (result.TotalFiles == 0)
        {
            outcome = "no supported images found";
        }
        else
        {
            outcome = "success";
        }

        sink.WriteLine(string.Empty);
        sink.WriteLine("Summary");
        sink.WriteLine($"  Result:     {outcome}");
        string model = string.IsNullOrWhiteSpace(result.BackendName)
            ? AppInfo.BackendDisplayName(options.Backend)
            : result.BackendName;
        if (options.Backend == BackendKind.Kandinsky)
        {
            model += $", creativity {options.Creativity}";
        }

        sink.WriteLine($"  Model:      {model}");
        sink.WriteLine($"  Total:      {result.TotalFiles}");
        sink.WriteLine($"  Processed:  {result.ProcessedFiles}");
        sink.WriteLine($"  Skipped:    {result.SkippedFiles}");
        sink.WriteLine($"  Failed:     {result.FailedFiles}");
        sink.WriteLine($"  Elapsed:    {FormatDuration(result.Elapsed)}");
        sink.WriteLine($"  Mode:       {mode}");
        sink.WriteLine(
            $"  Workers:    {result.WorkersUsed} used ({DescribeWorkers(options.Workers)} requested)");
        sink.WriteLine(
            $"  Scale:      {(options.DownscaleToOriginal
                ? "1x (original resolution)"
                : $"{options.Scale}x")}");
        sink.WriteLine($"  Output:     {outputPath}");
    }

    private static string FormatDuration(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    private static string DescribeWorkers(int workers) =>
        workers == 0
            ? "Auto"
            : workers.ToString(CultureInfo.InvariantCulture);

    private static string DescribeDevice(CliOptions options) =>
        options.Backend == BackendKind.Kandinsky
            ? "Sidecar (local Python; CUDA or CPU reported at run time)"
            : options.UseGpu
                ? "GPU (DirectML, automatic CPU fallback)"
                : "CPU (forced)";

    private static bool TryParse(string[] args, out CliOptions options, out string? error)
    {
        options = new CliOptions();
        error = null;

        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            switch (argument.ToLowerInvariant())
            {
                case "--cli":
                    break;

                case "--help":
                case "-h":
                    options.ShowHelp = true;
                    break;

                case "--version":
                case "-v":
                    options.ShowVersion = true;
                    break;

                case "--cpu":
                    options.UseGpu = false;
                    break;

                case "--downscale-to-original":
                    options.DownscaleToOriginal = true;
                    break;

                case "--overwrite":
                    options.SkipExisting = false;
                    break;

                case "--input":
                    if (!TryReadValue(args, ref index, "--input", out string? input, out error))
                    {
                        return false;
                    }

                    options.Input = input;
                    break;

                case "--output":
                    if (!TryReadValue(args, ref index, "--output", out string? output, out error))
                    {
                        return false;
                    }

                    options.Output = output;
                    break;

                case "--log":
                    if (!TryReadValue(args, ref index, "--log", out string? log, out error))
                    {
                        return false;
                    }

                    options.LogPath = log;
                    break;

                case "--rename-pattern":
                    if (!TryReadValue(
                            args,
                            ref index,
                            "--rename-pattern",
                            out string? renamePattern,
                            out error))
                    {
                        return false;
                    }

                    options.RenamePattern = renamePattern;
                    break;

                case "--rename-replacement":
                    if (!TryReadValue(
                            args,
                            ref index,
                            "--rename-replacement",
                            out string? renameReplacement,
                            out error))
                    {
                        return false;
                    }

                    options.RenameReplacement = renameReplacement ?? string.Empty;
                    break;

                case "--scale":
                    if (!TryReadValue(args, ref index, "--scale", out string? scaleText, out error))
                    {
                        return false;
                    }

                    if (!int.TryParse(
                            scaleText,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int scale) ||
                        scale is not (2 or 3 or 4))
                    {
                        error = "--scale must be 2, 3, or 4.";
                        return false;
                    }

                    options.Scale = scale;
                    break;

                case "--workers":
                    if (!TryReadValue(args, ref index, "--workers", out string? workersText, out error))
                    {
                        return false;
                    }

                    if (!int.TryParse(
                            workersText,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int workers) ||
                        workers is < 0 or > MaxWorkers)
                    {
                        error = "--workers must be 0 (Auto) or a value from 1 to 64.";
                        return false;
                    }

                    options.Workers = workers;
                    break;

                case "--backend":
                    if (!TryReadValue(args, ref index, "--backend", out string? backendText, out error))
                    {
                        return false;
                    }

                    if (string.Equals(backendText, "esrgan", StringComparison.OrdinalIgnoreCase))
                    {
                        options.Backend = BackendKind.Esrgan;
                    }
                    else if (string.Equals(backendText, "kandinsky", StringComparison.OrdinalIgnoreCase))
                    {
                        options.Backend = BackendKind.Kandinsky;
                    }
                    else
                    {
                        error = "--backend must be 'esrgan' or 'kandinsky'.";
                        return false;
                    }

                    break;

                case "--creativity":
                    if (!TryReadValue(
                            args,
                            ref index,
                            "--creativity",
                            out string? creativityText,
                            out error))
                    {
                        return false;
                    }

                    if (!int.TryParse(
                            creativityText,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out int creativity) ||
                        creativity is < 0 or > 8)
                    {
                        error = "--creativity must be a value from 0 to 8.";
                        return false;
                    }

                    options.Creativity = creativity;
                    options.CreativitySpecified = true;
                    break;

                default:
                    error = $"Unknown option: {argument}";
                    return false;
            }
        }

        return true;
    }

    private static bool TryReadValue(
        string[] args,
        ref int index,
        string option,
        out string? value,
        out string? error)
    {
        value = null;
        error = null;

        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            error = $"{option} requires a value.";
            return false;
        }

        value = args[++index];
        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"{option} requires a non-empty value.";
            return false;
        }

        return true;
    }

    private static void WriteHelp(TextWriter writer)
    {
        writer.WriteLine($"{AppInfo.Title} command line");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  FolderUpscaler.exe --cli --input <folder> --output <folder> [options]");
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine("  --input <folder>               Folder to scan recursively (required)");
        writer.WriteLine("  --output <folder>              Destination folder (required)");
        writer.WriteLine("  --scale 2|3|4                  Upscale factor (default: 4)");
        writer.WriteLine("  --backend esrgan|kandinsky     Super-resolution engine (default: esrgan)");
        writer.WriteLine("  --creativity 0..8              Kandinsky detail level; higher = more inventive (default: 4)");
        writer.WriteLine("  --workers 0..64                Files/tiles processed in parallel; 0 = Auto (default: 0)");
        writer.WriteLine("  --cpu                          Force CPU instead of DirectML GPU");
        writer.WriteLine("  --downscale-to-original        Run native 4x, then downscale to source size (1x)");
        writer.WriteLine("  --overwrite                    Re-process files that already exist");
        writer.WriteLine("  --log <file>                   Also write logs to a UTF-8 text file");
        writer.WriteLine("  --rename-pattern <regex>       Regex find applied to output base names");
        writer.WriteLine("  --rename-replacement <text>    Replacement text; omit to delete the match");
        writer.WriteLine("  --help                         Show this help");
        writer.WriteLine("  --version                      Show the version");
        writer.WriteLine();
        writer.WriteLine("Exit codes:");
        writer.WriteLine("  0  success (no failed files, not cancelled)");
        writer.WriteLine("  1  one or more files failed");
        writer.WriteLine("  2  invalid arguments or a fatal error");
        writer.WriteLine("  3  cancelled");
        writer.WriteLine();
        writer.WriteLine("Notes:");
        writer.WriteLine("  Existing destination files are skipped unless --overwrite is used.");
        writer.WriteLine("  GPU is the default and falls back to CPU automatically.");
        writer.WriteLine("  Kandinsky needs the local sidecar: run sidecar\\bootstrap.ps1 once, then it is");
        writer.WriteLine("  spawned automatically. --creativity applies only to kandinsky (0-8, default 4);");
        writer.WriteLine("  it is ignored with --backend esrgan.");
        writer.WriteLine("  Workers: Auto uses 3 on GPU and 2 on CPU; 1-64 accepted; higher values use more RAM.");
        writer.WriteLine("  --downscale-to-original ignores --scale and saves at each image's original size.");
        writer.WriteLine("  --rename-pattern uses .NET regular expressions on the output base name; the");
        writer.WriteLine("  extension is preserved. --rename-replacement supports $1 and ${name} substitutions.");
        writer.WriteLine("  This is a GUI-subsystem executable. In PowerShell, use Start-Process:");
        writer.WriteLine("    $p = Start-Process .\\FolderUpscaler.exe -Wait -PassThru -ArgumentList ...");
    }

    private sealed class CliOptions
    {
        public string? Input { get; set; }

        public string? Output { get; set; }

        public string? LogPath { get; set; }

        public string? RenamePattern { get; set; }

        public string RenameReplacement { get; set; } = string.Empty;

        public int Scale { get; set; } = 4;

        public BackendKind Backend { get; set; } = BackendKind.Esrgan;

        public int Creativity { get; set; } = 4;

        public bool CreativitySpecified { get; set; }

        public bool DownscaleToOriginal { get; set; }

        public int Workers { get; set; }

        public bool UseGpu { get; set; } = true;

        public bool SkipExisting { get; set; } = true;

        public bool ShowHelp { get; set; }

        public bool ShowVersion { get; set; }
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;

        public InlineProgress(Action<T> report)
        {
            _report = report;
        }

        public void Report(T value) => _report(value);
    }

    private sealed class OutputSink : IDisposable
    {
        private readonly object _gate = new();
        private readonly TextWriter _console;
        private readonly StreamWriter? _log;

        public OutputSink(TextWriter console, StreamWriter? log)
        {
            _console = console;
            _log = log;
        }

        public void WriteLine(string? text)
        {
            lock (_gate)
            {
                _console.WriteLine(text);
                TryWriteLog(text);
            }
        }

        public void WriteEngineLog(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            string[] lines = message.Replace("\r", string.Empty, StringComparison.Ordinal)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                WriteLine($"[{DateTime.Now:HH:mm:ss}] {line.TrimEnd()}");
            }
        }

        public void Flush()
        {
            lock (_gate)
            {
                _console.Flush();
                try
                {
                    _log?.Flush();
                }
                catch
                {
                    // Best effort on shutdown.
                }
            }
        }

        public void Dispose()
        {
            Flush();
            _log?.Dispose();
        }

        private void TryWriteLog(string? text)
        {
            if (_log is null)
            {
                return;
            }

            try
            {
                _log.WriteLine(text);
            }
            catch
            {
                // A full or disconnected log file must not stop an upscale.
            }
        }
    }
}
