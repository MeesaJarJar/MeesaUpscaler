using System.Diagnostics;
using FolderUpscaler.Core;
using FolderUpscaler.Core.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Xunit.Abstractions;

namespace FolderUpscaler.Core.Tests;

/// <summary>
/// Manual GPU checks. These pass without doing work unless FOLDERUPSCALER_TEST_GPU=1.
/// </summary>
[Collection(EngineCollection.Name)]
public sealed class ManualGpuTests
{
    private readonly ITestOutputHelper _output;

    public ManualGpuTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static bool GpuEnabled =>
        Environment.GetEnvironmentVariable("FOLDERUPSCALER_TEST_GPU") == "1";

    [Fact]
    public async Task ManualGpu_EndToEnd_32x32_Png()
    {
        if (!GpuEnabled)
        {
            return;
        }

        using var temp = new TempDirectory("manual-gpu");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        TestImages.SavePng(Path.Combine(input, "gpu.png"), 32, 32, new Rgba32(40, 80, 160));

        var logs = new List<string>();
        using var engine = new FolderUpscalerEngine();
        var stopwatch = Stopwatch.StartNew();
        BatchResult result = await engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = 4,
                UseGpu = true,
                SkipExisting = false,
            },
            progress: null,
            log: new InlineProgress<string>(line =>
            {
                lock (logs)
                {
                    logs.Add(line);
                }

                _output.WriteLine(line);
            }));
        stopwatch.Stop();

        _output.WriteLine(
            $"UsedGpu={result.UsedGpu}, WorkersUsed={result.WorkersUsed}, " +
            $"Processed={result.ProcessedFiles}, Failed={result.FailedFiles}, " +
            $"Wall={stopwatch.Elapsed.TotalSeconds:0.00}s, ReportedElapsed={result.Elapsed}");

        Assert.True(
            result.UsedGpu,
            "DirectML did not initialize. Logs:\n" + string.Join(Environment.NewLine, logs));
        Assert.Equal(1, result.ProcessedFiles);
        Assert.Equal(WorkerCount.GpuAuto, result.WorkersUsed);
        Assert.True(File.Exists(Path.Combine(output, "gpu.png")));
    }

    [Fact]
    public void ManualTileTiming_CpuVersusGpu()
    {
        if (!GpuEnabled)
        {
            return;
        }

        var gpuLogs = new List<string>();
        using var gpu = OnnxTileUpscaler.Create(useGpu: true, workers: 1, gpuLogs.Add);
        _output.WriteLine($"GPU session: {gpu.ModeDescription}, sessions={gpu.SessionCount}");

        double gpuMedian = TimeTiles(gpu, iterations: 5, out double[] gpuSamples);
        _output.WriteLine(
            $"GPU 224x224 tile ms: {string.Join(", ", gpuSamples.Select(v => v.ToString("0.0")))} " +
            $"(median {gpuMedian:0.0})");

        Assert.True(
            gpu.UsesGpu,
            "DirectML did not initialize. Logs:\n" + string.Join(Environment.NewLine, gpuLogs));

        var cpuLogs = new List<string>();
        using var cpu = OnnxTileUpscaler.Create(useGpu: false, workers: 1, cpuLogs.Add);
        _output.WriteLine($"CPU session: {cpu.ModeDescription}, sessions={cpu.SessionCount}");

        double cpuMedian = TimeTiles(cpu, iterations: 2, out double[] cpuSamples);
        _output.WriteLine(
            $"CPU 224x224 tile ms: {string.Join(", ", cpuSamples.Select(v => v.ToString("0.0")))} " +
            $"(median {cpuMedian:0.0})");

        _output.WriteLine($"Speedup (CPU/GPU): {cpuMedian / gpuMedian:0.0}x");
        Assert.True(gpuMedian > 0);
        Assert.True(cpuMedian > 0);
    }

    [Fact]
    public void ManualFallback_InvalidDirectMLDevice_FallsBackToCpu()
    {
        if (!GpuEnabled)
        {
            return;
        }

        var logs = new List<string>();
        using var upscaler = OnnxTileUpscaler.Create(
            useGpu: true,
            workers: 2,
            log: line =>
            {
                logs.Add(line);
                _output.WriteLine(line);
            },
            deviceId: 999);

        _output.WriteLine($"Fallback mode: {upscaler.ModeDescription}");

        Assert.False(upscaler.UsesGpu);
        Assert.Equal(1, upscaler.SessionCount);
        Assert.Contains(logs, line => line.Contains("DirectML is unavailable", StringComparison.Ordinal));

        TimeTiles(upscaler, iterations: 1, out _);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ManualGpu_WorkerCounts_ProduceCorrectOutput(int workers)
    {
        if (!GpuEnabled)
        {
            return;
        }

        using var temp = new TempDirectory($"manual-gpu-w{workers}");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        TestImages.SaveGradientPng(Path.Combine(input, "photo.png"), 256, 256);

        var logs = new List<string>();
        using var engine = new FolderUpscalerEngine();
        var stopwatch = Stopwatch.StartNew();
        BatchResult result = await engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = 4,
                UseGpu = true,
                SkipExisting = false,
                Workers = workers,
            },
            progress: null,
            log: new InlineProgress<string>(line =>
            {
                lock (logs)
                {
                    logs.Add(line);
                }

                _output.WriteLine(line);
            }));
        stopwatch.Stop();

        _output.WriteLine($"W={workers}: wall={stopwatch.Elapsed.TotalSeconds:0.00}s, " +
                          $"WorkersUsed={result.WorkersUsed}, Sessions in logs above.");

        Assert.True(
            result.UsedGpu,
            "DirectML did not initialize. Logs:\n" + string.Join(Environment.NewLine, logs));
        Assert.Equal(1, result.ProcessedFiles);
        Assert.Equal(workers, result.WorkersUsed);

        string destination = Path.Combine(output, "photo.png");
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal(1024, image.Width);
        Assert.Equal(1024, image.Height);
    }

    [Fact]
    public async Task ManualGpu_WorkerCounts_MatchBaselineBytes()
    {
        if (!GpuEnabled)
        {
            return;
        }

        using var temp = new TempDirectory("manual-gpu-bytes");
        string input = temp.CreateSubdirectory("in");
        TestImages.SaveGradientPng(Path.Combine(input, "photo.png"), 256, 256);

        var timings = new List<string>();
        string? baselineHash = null;

        foreach (int workers in new[] { 1, 2, 3, 4 })
        {
            string output = Path.Combine(temp.Path, $"out-w{workers}");
            using var engine = new FolderUpscalerEngine();
            var stopwatch = Stopwatch.StartNew();
            BatchResult result = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = output,
                    Scale = 4,
                    UseGpu = true,
                    SkipExisting = false,
                    Workers = workers,
                });
            stopwatch.Stop();

            Assert.True(result.UsedGpu, "DirectML did not initialize.");
            Assert.Equal(1, result.ProcessedFiles);
            Assert.Equal(workers, result.WorkersUsed);

            string hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    File.ReadAllBytes(Path.Combine(output, "photo.png"))));
            timings.Add($"W={workers}: {stopwatch.Elapsed.TotalSeconds:0.00}s, {hash[..16]}");

            baselineHash ??= hash;
            Assert.Equal(baselineHash, hash);
        }

        foreach (string timing in timings)
        {
            _output.WriteLine(timing);
        }
    }

    [Fact]
    public async Task ManualGpu_TileConcurrency_20PlusTiles_NoCrash()
    {
        if (!GpuEnabled)
        {
            return;
        }

        using var temp = new TempDirectory("manual-gpu-tiles");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        TestImages.SaveGradientPng(Path.Combine(input, "large.png"), 1024, 768);

        var logs = new List<string>();
        using var engine = new FolderUpscalerEngine();

        async Task<BatchResult> RunAsync()
        {
            var stopwatch = Stopwatch.StartNew();
            BatchResult result = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = output,
                    Scale = 4,
                    UseGpu = true,
                    SkipExisting = false,
                    Workers = 4,
                },
                progress: null,
                log: new InlineProgress<string>(line =>
                {
                    lock (logs)
                    {
                        logs.Add(line);
                    }

                    _output.WriteLine(line);
                }));
            _output.WriteLine(
                $"24-tile run: wall={stopwatch.Elapsed.TotalSeconds:0.00}s, " +
                $"WorkersUsed={result.WorkersUsed}, Processed={result.ProcessedFiles}");
            return result;
        }

        BatchResult cold = await RunAsync();
        BatchResult warm = await RunAsync();

        Assert.True(
            cold.UsedGpu,
            "DirectML did not initialize. Logs:\n" + string.Join(Environment.NewLine, logs));
        Assert.Equal(1, cold.ProcessedFiles);
        Assert.Equal(1, warm.ProcessedFiles);
        Assert.Equal(4, warm.WorkersUsed);

        string destination = Path.Combine(output, "large.png");
        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal(4096, image.Width);
        Assert.Equal(3072, image.Height);

        Assert.Empty(Directory.EnumerateFiles(output, "*.tmp", SearchOption.AllDirectories));
    }

    private static double TimeTiles(
        OnnxTileUpscaler upscaler,
        int iterations,
        out double[] samples)
    {
        var buffers = new TileBuffers();
        for (int i = 0; i < buffers.Input.Length; i++)
        {
            buffers.Input[i] = (i % 255) / 255f;
        }

        // Prime the input-dependent paths once; the session itself was already warmed up.
        upscaler.RunTile(buffers.Input, buffers.Output);

        samples = new double[iterations];
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            var stopwatch = Stopwatch.StartNew();
            upscaler.RunTile(buffers.Input, buffers.Output);
            stopwatch.Stop();
            samples[iteration] = stopwatch.Elapsed.TotalMilliseconds;
        }

        double[] sorted = samples.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }
}
