using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FolderUpscaler.Core;
using FolderUpscaler.Core.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace FolderUpscaler.Benchmarks;

internal static class Program
{
    private const int ProbeTiles = 20;
    private const int ProbeTasks = 4;

    private static async Task<int> Main(string[] args)
    {
        string mode = (args.FirstOrDefault() ?? "all").ToLowerInvariant();
        string root = Path.Combine(
            Path.GetTempPath(),
            "opencode",
            "FolderUpscalerBench",
            DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        Directory.CreateDirectory(root);
        Console.WriteLine($"Benchmark root: {root}");
        Console.WriteLine($"CPU logical processors: {Environment.ProcessorCount}");

        try
        {
            switch (mode)
            {
                case "bench":
                    await RunBenchmarksAsync(root);
                    break;
                case "probe":
                    ProbeDml(includeSameSession: !args.Contains("--skip-same", StringComparer.OrdinalIgnoreCase));
                    break;
                case "stress":
                    await RunStressAsync(root);
                    break;
                case "cpucompare":
                    await RunCpuCompareAsync(root);
                    break;
                case "all":
                    await RunBenchmarksAsync(root);
                    await RunStressAsync(root);
                    Console.WriteLine();
                    Console.WriteLine("Probe skipped (run 'probe' separately; a native DML failure can kill the process).");
                    break;
                default:
                    Console.WriteLine("Usage: FolderUpscaler.Benchmarks [bench|probe|stress|all]");
                    return 2;
            }

            return 0;
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("FOLDERUPSCALER_KEEP_TEST_OUTPUT") != "1")
            {
                try
                {
                    Directory.Delete(root, recursive: true);
                }
                catch
                {
                    // Best effort.
                }
            }
        }
    }

    private static async Task RunBenchmarksAsync(string root)
    {
        string smallSet = CreateSmallSet(root);
        string large512 = CreateGradientImage(root, "large512", 512, 512);

        var results = new List<CaseResult>
        {
            await RunCaseAsync("A CPU small 2x", smallSet, 2, useGpu: false, workers: 1, root),
            await RunCaseAsync("A CPU small 2x", smallSet, 2, useGpu: false, workers: 0, root),
            await RunCaseAsync("A CPU small 2x", smallSet, 2, useGpu: false, workers: 4, root),

            await RunCaseAsync("B GPU small 4x", smallSet, 4, useGpu: true, workers: 1, root),
            await RunCaseAsync("B GPU small 4x", smallSet, 4, useGpu: true, workers: 2, root),
            await RunCaseAsync("B GPU small 4x", smallSet, 4, useGpu: true, workers: 0, root),
            await RunCaseAsync("B GPU small 4x", smallSet, 4, useGpu: true, workers: 4, root),

            await RunCaseAsync("C GPU 512 4x", large512, 4, useGpu: true, workers: 1, root),
            await RunCaseAsync("C GPU 512 4x", large512, 4, useGpu: true, workers: 2, root),
            await RunCaseAsync("C GPU 512 4x", large512, 4, useGpu: true, workers: 0, root),

            await RunCaseAsync("D CPU 512 2x", large512, 2, useGpu: false, workers: 1, root),
            await RunCaseAsync("D CPU 512 2x", large512, 2, useGpu: false, workers: 0, root),
        };

        Console.WriteLine();
        Console.WriteLine(
            "Case                     W   GPU  Sessions Tiles  Cold(s)  Warm(s)  Processed Failed");
        Console.WriteLine(new string('-', 92));

        foreach (CaseResult result in results)
        {
            Console.WriteLine(
                $"{result.Label,-24} {result.Workers,3} {result.UsedGpu,5} " +
                $"{result.Sessions,8} {result.Tiles,5} {result.ColdSeconds,8:0.00} " +
                $"{result.WarmSeconds,8:0.00} {result.Processed,10} {result.Failed,6}");
        }

        Console.WriteLine();
        Console.WriteLine("Relevant setup logs:");
        foreach (CaseResult result in results)
        {
            foreach (string line in result.SetupLogs)
            {
                Console.WriteLine($"  [{result.Label} W={result.Workers}] {line}");
            }
        }
    }

    private static async Task RunCpuCompareAsync(string root)
    {
        string smallSet = CreateSmallSet(root);
        string large512 = CreateGradientImage(root, "large512", 512, 512);
        string warmInput = CreateGradientImage(root, "warm", 16, 16);

        using var singleEngine = new FolderUpscalerEngine();
        using var autoEngine = new FolderUpscalerEngine();

        async Task WarmAsync(FolderUpscalerEngine engine, int workers, string label)
        {
            await engine.UpscaleFolderAsync(new BatchRequest
            {
                InputFolder = warmInput,
                OutputFolder = Path.Combine(root, "cpucompare-warm", label),
                Scale = 2,
                UseGpu = false,
                SkipExisting = false,
                Workers = workers,
            });
        }

        await WarmAsync(singleEngine, 1, "w1");
        await WarmAsync(autoEngine, 0, "auto");

        var samples = new List<CpuSample>();

        async Task MeasureAsync(
            string label,
            string input,
            int scale,
            FolderUpscalerEngine engine,
            int workers,
            string mode,
            int round)
        {
            var stopwatch = Stopwatch.StartNew();
            BatchResult result = await engine.UpscaleFolderAsync(new BatchRequest
            {
                InputFolder = input,
                OutputFolder = Path.Combine(root, "cpucompare-out", $"{label}-{mode}-{round}"),
                Scale = scale,
                UseGpu = false,
                SkipExisting = false,
                Workers = workers,
            });
            stopwatch.Stop();

            samples.Add(new CpuSample(label, mode, round, stopwatch.Elapsed.TotalSeconds, result.ProcessedFiles));
        }

        for (int round = 1; round <= 2; round++)
        {
            await MeasureAsync("A small 2x", smallSet, 2, singleEngine, 1, "W=1", round);
            await MeasureAsync("A small 2x", smallSet, 2, autoEngine, 0, $"Auto({WorkerCount.CpuAuto})", round);
            await MeasureAsync("D 512 2x", large512, 2, singleEngine, 1, "W=1", round);
            await MeasureAsync("D 512 2x", large512, 2, autoEngine, 0, $"Auto({WorkerCount.CpuAuto})", round);
        }

        Console.WriteLine();
        Console.WriteLine("Interleaved CPU comparison (two rounds; medians):");
        foreach (IGrouping<(string Label, string Mode), CpuSample> group in samples
                     .GroupBy(sample => (sample.Label, sample.Mode)))
        {
            double[] times = group.Select(sample => sample.Seconds).OrderBy(value => value).ToArray();
            double median = times.Length % 2 == 1
                ? times[times.Length / 2]
                : (times[(times.Length / 2) - 1] + times[times.Length / 2]) / 2;

            Console.WriteLine(
                $"  {group.Key.Label,-12} {group.Key.Mode,-10} " +
                $"rounds=[{string.Join(", ", times.Select(value => value.ToString("0.00")))}] " +
                $"median={median:0.00}s");
        }
    }

    private static async Task<CaseResult> RunCaseAsync(
        string label,
        string inputFolder,
        int scale,
        bool useGpu,
        int workers,
        string root)
    {
        string outputFolder = Path.Combine(
            root,
            "out",
            $"{Sanitize(label)}-w{workers}");

        var logs = new List<string>();
        var log = new ActionProgress<string>(line =>
        {
            lock (logs)
            {
                logs.Add(line);
            }
        });

        using var engine = new FolderUpscalerEngine();

        async Task<(double WallSeconds, BatchResult Result)> RunOnceAsync()
        {
            var stopwatch = Stopwatch.StartNew();
            BatchResult result = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = inputFolder,
                    OutputFolder = outputFolder,
                    Scale = scale,
                    UseGpu = useGpu,
                    SkipExisting = false,
                    Workers = workers,
                },
                progress: null,
                log: log);
            stopwatch.Stop();
            return (stopwatch.Elapsed.TotalSeconds, result);
        }

        (double coldSeconds, BatchResult cold) = await RunOnceAsync();
        (double warmSeconds, BatchResult warm) = await RunOnceAsync();

        string[] setupLines;
        lock (logs)
        {
            setupLines = logs
                .Where(line =>
                    line.Contains("ready on", StringComparison.Ordinal) ||
                    line.StartsWith("Workers:", StringComparison.Ordinal) ||
                    line.Contains("DirectML", StringComparison.Ordinal) ||
                    line.Contains("cached", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }

        return new CaseResult(
            label,
            workers,
            warm.UsedGpu,
            ParseSessions(logs, warm.UsedGpu),
            CountTiles(inputFolder, scale),
            coldSeconds,
            warmSeconds,
            warm.ProcessedFiles,
            warm.FailedFiles,
            setupLines);
    }

    private static async Task RunStressAsync(string root)
    {
        string input = CreateGradientImage(root, "stress-in", 1024, 768);
        string outputW1 = Path.Combine(root, "stress-out-w1");
        string outputW4 = Path.Combine(root, "stress-out-w4");

        Console.WriteLine();
        Console.WriteLine("== GPU W=1 vs W=4 stress (24 tiles, 1024x768 -> 4096x3072) ==");
        Console.WriteLine($"GPU memory before: {GpuMemory()}");

        BatchResult resultW1;
        double wallW1;
        using (var engine = new FolderUpscalerEngine())
        {
            var stopwatch = Stopwatch.StartNew();
            resultW1 = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = outputW1,
                    Scale = 4,
                    UseGpu = true,
                    SkipExisting = false,
                    Workers = 1,
                });
            stopwatch.Stop();
            wallW1 = stopwatch.Elapsed.TotalSeconds;
        }

        BatchResult resultW4;
        double wallW4Cold;
        double wallW4Warm;
        using (var engine = new FolderUpscalerEngine())
        {
            var coldWatch = Stopwatch.StartNew();
            await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = outputW4,
                    Scale = 4,
                    UseGpu = true,
                    SkipExisting = false,
                    Workers = 4,
                });
            coldWatch.Stop();
            wallW4Cold = coldWatch.Elapsed.TotalSeconds;

            var warmWatch = Stopwatch.StartNew();
            resultW4 = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = outputW4,
                    Scale = 4,
                    UseGpu = true,
                    SkipExisting = false,
                    Workers = 4,
                });
            warmWatch.Stop();
            wallW4Warm = warmWatch.Elapsed.TotalSeconds;
        }

        string pathW1 = Path.Combine(outputW1, "stress-in.png");
        string pathW4 = Path.Combine(outputW4, "stress-in.png");

        bool exists = File.Exists(pathW1) && File.Exists(pathW4);
        string hashW1 = exists ? HashFile(pathW1) : "missing";
        string hashW4 = exists ? HashFile(pathW4) : "missing";
        bool identical = hashW1 == hashW4;

        string dimensions = "n/a";
        if (exists)
        {
            using var image = Image.Load<Rgba32>(pathW4);
            dimensions = $"{image.Width}x{image.Height}";
        }

        Console.WriteLine(
            $"W=1: wall={wallW1:0.00}s, processed={resultW1.ProcessedFiles}, " +
            $"failed={resultW1.FailedFiles}, gpu={resultW1.UsedGpu}");
        Console.WriteLine(
            $"W=4: cold={wallW4Cold:0.00}s, warm={wallW4Warm:0.00}s, " +
            $"processed={resultW4.ProcessedFiles}, failed={resultW4.FailedFiles}, " +
            $"gpu={resultW4.UsedGpu}");
        Console.WriteLine($"Output: {dimensions}, identical bytes W=1 vs W=4: {identical}");
        Console.WriteLine($"Hashes: W1={hashW1[..16]} W4={hashW4[..16]}");
        Console.WriteLine($"GPU memory after: {GpuMemory()}");

        string[] temps = Directory.Exists(outputW4)
            ? Directory.GetFiles(outputW4, "*.tmp", SearchOption.AllDirectories)
            : Array.Empty<string>();

        Console.WriteLine($"Temp files left: {temps.Length}");
    }

    private static void ProbeDml(bool includeSameSession)
    {
        Console.WriteLine("== DirectML concurrency probe ==");
        Console.WriteLine($"Probe tiles: {ProbeTiles}, concurrent tasks: {ProbeTasks}");
        Console.WriteLine($"GPU memory before: {GpuMemory()}");

        string[] baselineHashes;
        double baselineSeconds;

        Console.WriteLine();
        Console.WriteLine("Phase 1: one DML session, sequential Run calls");
        using (var upscaler = OnnxTileUpscaler.CreateSingleSessionForProbe(true, Console.WriteLine))
        {
            var buffers = new TileBuffers();
            FillInput(buffers, tileIndex: 999);
            upscaler.RunTile(buffers.Input, buffers.Output);

            baselineHashes = new string[ProbeTiles];
            var stopwatch = Stopwatch.StartNew();
            for (int tile = 0; tile < ProbeTiles; tile++)
            {
                FillInput(buffers, tile);
                upscaler.RunTile(buffers.Input, buffers.Output);
                baselineHashes[tile] = HashFloats(buffers.Output);
            }

            stopwatch.Stop();
            baselineSeconds = stopwatch.Elapsed.TotalSeconds;
        }

        Console.WriteLine(
            $"  wall={baselineSeconds:0.000}s, per tile={baselineSeconds / ProbeTiles * 1000:0.0} ms");
        Console.WriteLine($"  GPU memory after: {GpuMemory()}");

        if (includeSameSession)
        {
            Console.WriteLine();
            Console.WriteLine("Phase 2: one DML session, 4 concurrent Run calls");
            RunConcurrentProbe(
                "same-session",
                () => OnnxTileUpscaler.CreateSingleSessionForProbe(true, Console.WriteLine),
                baselineHashes,
                baselineSeconds);
        }
        else
        {
            Console.WriteLine();
            Console.WriteLine("Phase 2 skipped (same-session concurrency is known unsafe on DirectML).");
        }

        Console.WriteLine();
        Console.WriteLine("Phase 3: four DML sessions, one leased per call");
        RunConcurrentProbe(
            "session-pool",
            () => OnnxTileUpscaler.Create(useGpu: true, workers: 4, Console.WriteLine),
            baselineHashes,
            baselineSeconds);
    }

    private static void RunConcurrentProbe(
        string label,
        Func<OnnxTileUpscaler> factory,
        string[] baselineHashes,
        double baselineSeconds)
    {
        OnnxTileUpscaler upscaler;
        try
        {
            upscaler = factory();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  {label}: failed to create sessions: {ex.GetBaseException().Message}");
            return;
        }

        using (upscaler)
        {
            if (!upscaler.UsesGpu)
            {
                Console.WriteLine($"  {label}: DirectML unavailable, fell back to CPU; skipping.");
                return;
            }

            Console.WriteLine($"  {label}: sessions={upscaler.SessionCount}");

            // Sequential warmup outside the timed region.
            var warmBuffers = new TileBuffers();
            FillInput(warmBuffers, 500);
            upscaler.RunTile(warmBuffers.Input, warmBuffers.Output);

            string[] hashes = new string[ProbeTiles];
            var errors = new List<string>();
            int perTask = ProbeTiles / ProbeTasks;
            var stopwatch = Stopwatch.StartNew();

            Task[] tasks = Enumerable.Range(0, ProbeTasks)
                .Select(task => Task.Run(() =>
                {
                    var buffers = new TileBuffers();
                    for (int offset = 0; offset < perTask; offset++)
                    {
                        int tile = (task * perTask) + offset;
                        try
                        {
                            FillInput(buffers, tile);
                            upscaler.RunTile(buffers.Input, buffers.Output);
                            hashes[tile] = HashFloats(buffers.Output);
                        }
                        catch (Exception ex)
                        {
                            lock (errors)
                            {
                                errors.Add($"tile {tile}: {ex.GetBaseException().Message}");
                            }

                            return;
                        }
                    }
                }))
                .ToArray();

            try
            {
                Task.WaitAll(tasks);
            }
            catch (Exception ex)
            {
                errors.Add(ex.GetBaseException().Message);
            }

            stopwatch.Stop();
            double seconds = stopwatch.Elapsed.TotalSeconds;

            int mismatches = 0;
            for (int tile = 0; tile < ProbeTiles; tile++)
            {
                if (!string.Equals(hashes[tile], baselineHashes[tile], StringComparison.Ordinal))
                {
                    mismatches++;
                }
            }

            Console.WriteLine(
                $"  {label}: wall={seconds:0.000}s, per tile={seconds / ProbeTiles * 1000:0.0} ms, " +
                $"speedup vs sequential={baselineSeconds / seconds:0.00}x");
            Console.WriteLine(
                $"  {label}: mismatched outputs={mismatches}/{ProbeTiles}, errors={errors.Count}");

            foreach (string error in errors.Take(5))
            {
                Console.WriteLine($"    error: {error}");
            }

            Console.WriteLine($"  {label}: GPU memory after: {GpuMemory()}");
        }
    }

    private static string CreateSmallSet(string root)
    {
        string folder = Path.Combine(root, "small-in");
        Directory.CreateDirectory(folder);

        for (int i = 0; i < 6; i++)
        {
            SaveGradientPng(Path.Combine(folder, $"small-{i}.png"), 96, 64, seed: i * 13);
        }

        return folder;
    }

    private static string CreateGradientImage(string root, string name, int width, int height)
    {
        string folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        SaveGradientPng(Path.Combine(folder, $"{name}.png"), width, height, seed: 7);
        return folder;
    }

    private static void SaveGradientPng(string path, int width, int height, int seed)
    {
        using var image = new Image<Rgba32>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image[x, y] = new Rgba32(
                    (byte)((x + seed) % 256),
                    (byte)((y * 3 + seed) % 256),
                    (byte)((x + y) % 256));
            }
        }

        image.Save(path);
    }

    private static int CountTiles(string inputFolder, int scale)
    {
        int tiles = 0;
        foreach (string path in Directory.EnumerateFiles(inputFolder, "*.png", SearchOption.AllDirectories))
        {
            ImageInfo info = Image.Identify(path);
            tiles += TileMath.TileCount(info.Width) * TileMath.TileCount(info.Height);
        }

        return tiles;
    }

    private static int ParseSessions(List<string> logs, bool usedGpu)
    {
        string joined;
        lock (logs)
        {
            joined = string.Join('\n', logs);
        }

        Match match = Regex.Match(joined, @"with (\d+) session\(s\)");
        if (match.Success && int.TryParse(match.Groups[1].Value, out int sessions))
        {
            return sessions;
        }

        return usedGpu ? WorkerCount.MaxGpuSessions : 1;
    }

    private static void FillInput(TileBuffers buffers, int tileIndex)
    {
        for (int i = 0; i < buffers.Input.Length; i++)
        {
            buffers.Input[i] = ((i * 13) + (tileIndex * 7919)) % 251 / 251f;
        }
    }

    private static string HashFloats(float[] values)
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(values.AsSpan());
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static string GpuMemory()
    {
        try
        {
            var startInfo = new ProcessStartInfo(
                "nvidia-smi",
                "--query-gpu=memory.used --format=csv,noheader,nounits")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return "n/a";
            }

            string output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(5000);
            return string.IsNullOrEmpty(output) ? "n/a" : $"{output} MiB";
        }
        catch
        {
            return "n/a";
        }
    }

    private static string Sanitize(string label) =>
        string.Concat(label.Select(character =>
            char.IsLetterOrDigit(character) ? character : '-'));

    private sealed record CpuSample(
        string Label,
        string Mode,
        int Round,
        double Seconds,
        int Processed);

    private sealed record CaseResult(
        string Label,
        int Workers,
        bool UsedGpu,
        int Sessions,
        int Tiles,
        double ColdSeconds,
        double WarmSeconds,
        int Processed,
        int Failed,
        string[] SetupLogs);

    private sealed class ActionProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}
