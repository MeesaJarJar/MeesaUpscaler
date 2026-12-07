using FolderUpscaler.Core;
using FolderUpscaler.Core.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace FolderUpscaler.Core.Tests;

[Collection(EngineCollection.Name)]
public sealed class ConcurrencyTests
{
    private readonly EngineFixture _fixture;

    public ConcurrencyTests(EngineFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65)]
    [InlineData(100)]
    public void Workers_OutOfRange_ThrowsBeforeWork(int workers)
    {
        using var temp = new TempDirectory("workers-invalid");
        string input = temp.CreateSubdirectory("in");

        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "out"),
            Scale = 2,
            UseGpu = false,
            SkipExisting = false,
            Workers = workers,
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(request); });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(64)]
    public async Task Workers_ValidValues_EmptyFolderDoesNoWork(int workers)
    {
        using var temp = new TempDirectory($"workers-valid-{workers}");
        string input = temp.CreateSubdirectory("in");

        BatchResult result = await _fixture.Engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = Path.Combine(temp.Path, "out"),
                Scale = 2,
                UseGpu = false,
                SkipExisting = false,
                Workers = workers,
            });

        Assert.Equal(0, result.TotalFiles);
        Assert.Equal(0, result.WorkersUsed);
        Assert.False(result.UsedGpu);
        Assert.False(result.Cancelled);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task FourSmallFiles_AtW3AndW4_MatchW1Bytes(int workers)
    {
        using var temp = new TempDirectory($"w1-vs-w{workers}");
        string input = temp.CreateSubdirectory("in");

        var files = new (string RelativePath, int Width, int Height)[]
        {
            ("a.png", 40, 24),
            (Path.Combine("nested", "b.png"), 96, 64),
            (Path.Combine("nested", "deep", "c.png"), 32, 32),
            ("d.png", 17, 23),
        };

        foreach ((string relativePath, int width, int height) in files)
        {
            TestImages.SaveGradientPng(Path.Combine(input, relativePath), width, height);
        }

        string outputW1 = Path.Combine(temp.Path, "out-w1");
        string outputParallel = Path.Combine(temp.Path, $"out-w{workers}");

        using (var engine = new FolderUpscalerEngine())
        {
            BatchResult result = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = outputW1,
                    Scale = 2,
                    UseGpu = false,
                    SkipExisting = false,
                    Workers = 1,
                });

            Assert.Equal(files.Length, result.ProcessedFiles);
            Assert.Equal(1, result.WorkersUsed);
            Assert.False(result.Cancelled);
        }

        using (var engine = new FolderUpscalerEngine())
        {
            BatchResult result = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = outputParallel,
                    Scale = 2,
                    UseGpu = false,
                    SkipExisting = false,
                    Workers = workers,
                });

            Assert.Equal(files.Length, result.ProcessedFiles);
            Assert.Equal(workers, result.WorkersUsed);
            Assert.False(result.Cancelled);
        }

        foreach ((string relativePath, int width, int height) in files)
        {
            string pathW1 = Path.Combine(outputW1, relativePath);
            string pathParallel = Path.Combine(outputParallel, relativePath);

            Assert.True(File.Exists(pathW1), $"Missing W=1 output: {relativePath}");
            Assert.True(File.Exists(pathParallel), $"Missing W={workers} output: {relativePath}");
            Assert.Equal(File.ReadAllBytes(pathW1), File.ReadAllBytes(pathParallel));

            using var image = Image.Load<Rgba32>(pathParallel);
            Assert.Equal(width * 2, image.Width);
            Assert.Equal(height * 2, image.Height);
        }
    }

    [Fact]
    public async Task FourSmallFiles_AtW4_NeverExceedPlannedTileWorkers()
    {
        using var temp = new TempDirectory("w4-tile-bound");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");

        // Each image is 2x2 core tiles, so four files would offer up to 16 tile runs to the
        // scheduler. The backend must cap aggregate tile work at the planned worker count.
        var files = new (string RelativePath, int Width, int Height)[]
        {
            ("a.png", 200, 200),
            (Path.Combine("nested", "b.png"), 193, 260),
            (Path.Combine("nested", "deep", "c.png"), 260, 193),
            ("d.png", 210, 210),
        };

        foreach ((string relativePath, int width, int height) in files)
        {
            TestImages.SaveGradientPng(Path.Combine(input, relativePath), width, height);
        }

        using var engine = new FolderUpscalerEngine();
        BatchResult result = await engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = 2,
                UseGpu = false,
                SkipExisting = false,
                Workers = 4,
            });

        Assert.Equal(files.Length, result.ProcessedFiles);
        Assert.Equal(4, result.WorkersUsed);
        Assert.False(result.Cancelled);
        Assert.Equal(16, EngineDiagnostics.TileRuns);
        Assert.True(
            EngineDiagnostics.MaxConcurrentTileWorkers <= 4,
            $"Aggregate tile workers must not exceed the planned 4, " +
            $"observed {EngineDiagnostics.MaxConcurrentTileWorkers}.");
    }

    [Fact]
    public async Task OneLargeImage_AtW4_MatchesW1BytesAndUsesMultipleTileWorkers()
    {
        using var temp = new TempDirectory("tile-concurrency");
        string input = temp.CreateSubdirectory("in");
        TestImages.SaveGradientPng(Path.Combine(input, "large.png"), 512, 512);

        string outputW1 = Path.Combine(temp.Path, "out-w1");
        using (var engine = new FolderUpscalerEngine())
        {
            BatchResult resultW1 = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = outputW1,
                    Scale = 4,
                    UseGpu = false,
                    SkipExisting = false,
                    Workers = 1,
                });

            Assert.Equal(1, resultW1.ProcessedFiles);
            Assert.Equal(1, resultW1.WorkersUsed);
        }

        string outputW4 = Path.Combine(temp.Path, "out-w4");
        var logs = new List<string>();
        using (var engine = new FolderUpscalerEngine())
        {
            BatchResult resultW4 = await engine.UpscaleFolderAsync(
                new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = outputW4,
                    Scale = 4,
                    UseGpu = false,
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
                }));

            Assert.Equal(1, resultW4.ProcessedFiles);
            Assert.Equal(4, resultW4.WorkersUsed);
        }

        Assert.Equal(9, EngineDiagnostics.TileRuns);
        Assert.True(
            EngineDiagnostics.MaxConcurrentTileWorkers >= 2,
            $"Expected tile concurrency, observed max {EngineDiagnostics.MaxConcurrentTileWorkers}.");

        string pathW1 = Path.Combine(outputW1, "large.png");
        string pathW4 = Path.Combine(outputW4, "large.png");
        Assert.Equal(File.ReadAllBytes(pathW1), File.ReadAllBytes(pathW4));

        using var image = Image.Load<Rgba32>(pathW4);
        Assert.Equal(2048, image.Width);
        Assert.Equal(2048, image.Height);
        Assert.Contains(logs, line => line.Contains("Workers: 4 (explicit)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CorruptFile_AtW4_FailsOnlyThatFile()
    {
        using var temp = new TempDirectory("w4-corrupt");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");

        TestImages.SavePng(Path.Combine(input, "a-good.png"), 32, 32, new Rgba32(10, 200, 30));
        File.WriteAllBytes(
            Path.Combine(input, "b-bad.png"),
            new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
        TestImages.SavePng(Path.Combine(input, "c-good.png"), 32, 32, new Rgba32(30, 10, 200));
        TestImages.SavePng(Path.Combine(input, "d-good.png"), 32, 32, new Rgba32(200, 30, 10));

        var logs = new List<string>();
        BatchResult result = await _fixture.Engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = 2,
                UseGpu = false,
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
            }));

        Assert.Equal(4, result.TotalFiles);
        Assert.Equal(3, result.ProcessedFiles);
        Assert.Equal(1, result.FailedFiles);
        Assert.False(result.Cancelled);

        foreach (string name in new[] { "a-good.png", "c-good.png", "d-good.png" })
        {
            string destination = Path.Combine(output, name);
            Assert.True(File.Exists(destination), $"Missing output: {name}");
            using var image = Image.Load<Rgba32>(destination);
            Assert.Equal(64, image.Width);
            Assert.Equal(64, image.Height);
        }

        Assert.False(File.Exists(Path.Combine(output, "b-bad.png")));
        Assert.Contains(logs, line => line.StartsWith("FAILED b-bad.png:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_AtW4_LeavesOnlyCompleteFilesAndNoTemps()
    {
        using var temp = new TempDirectory("w4-cancel");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");

        for (int i = 0; i < 8; i++)
        {
            TestImages.SavePng(
                Path.Combine(input, $"f{i}.png"),
                32,
                32,
                new Rgba32((byte)(i * 25), 80, 160));
        }

        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress<BatchProgress>(update =>
        {
            if (update.CompletedFiles >= 1 && update.ActiveFiles > 0)
            {
                cts.Cancel();
            }
        });

        BatchResult result = await _fixture.Engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = 2,
                UseGpu = false,
                SkipExisting = false,
                Workers = 4,
            },
            progress,
            log: null,
            cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.True(result.ProcessedFiles >= 1, "At least the first finished file should survive.");
        Assert.True(result.ProcessedFiles < 8, "Cancellation should stop the second group.");
        Assert.Equal(0, result.FailedFiles);

        if (Directory.Exists(output))
        {
            Assert.Empty(Directory.EnumerateFiles(output, "*.tmp", SearchOption.AllDirectories));

            string[] destinations = Directory
                .EnumerateFiles(output, "*.png", SearchOption.AllDirectories)
                .ToArray();

            Assert.Equal(result.ProcessedFiles, destinations.Length);

            foreach (string destination in destinations)
            {
                using var image = Image.Load<Rgba32>(destination);
                Assert.Equal(64, image.Width);
                Assert.Equal(64, image.Height);
            }
        }
    }

    [Fact]
    public async Task Progress_ReportsActiveFilesAndStaysMonotonic()
    {
        using var temp = new TempDirectory("w4-progress");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");

        for (int i = 0; i < 4; i++)
        {
            TestImages.SavePng(
                Path.Combine(input, $"p{i}.png"),
                32,
                32,
                new Rgba32(40, (byte)(i * 50), 120));
        }

        var updates = new List<BatchProgress>();
        BatchResult result = await _fixture.Engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = 2,
                UseGpu = false,
                SkipExisting = false,
                Workers = 4,
            },
            new InlineProgress<BatchProgress>(update =>
            {
                lock (updates)
                {
                    updates.Add(update);
                }
            }));

        Assert.Equal(4, result.ProcessedFiles);
        Assert.True(updates.Count > 0);
        Assert.Contains(updates, update => update.ActiveFiles > 1);
        Assert.Contains(
            updates,
            update => update.ActiveFiles > 1 &&
                      update.CurrentFile == $"{update.ActiveFiles} files in parallel");

        for (int i = 0; i < updates.Count; i++)
        {
            BatchProgress update = updates[i];
            Assert.InRange(update.OverallFraction, 0d, 1d);
            Assert.InRange(update.ActiveFiles, 0, 4);
            Assert.True(
                update.CompletedFiles == 4 || update.OverallFraction < 1d,
                "Progress reached 100% before every file was saved.");

            if (i > 0)
            {
                Assert.True(
                    update.OverallFraction + 1e-9 >= updates[i - 1].OverallFraction,
                    "Overall progress must not move backwards.");
            }
        }

        BatchProgress final = updates[^1];
        Assert.Equal(4, final.CompletedFiles);
        Assert.Equal(0, final.ActiveFiles);
        Assert.Equal(1d, final.OverallFraction, precision: 6);
        Assert.True(final.CurrentFile.Length > 0);
        Assert.False(Path.IsPathRooted(final.CurrentFile));
    }

    [Fact]
    public async Task AutoWorkers_AreReportedInLogsAndResult()
    {
        using var temp = new TempDirectory("auto-workers");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        TestImages.SavePng(Path.Combine(input, "one.png"), 16, 16, new Rgba32(1, 2, 3));

        var logs = new List<string>();
        BatchResult result = await _fixture.Engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = 2,
                UseGpu = false,
                SkipExisting = false,
                Workers = 0,
            },
            progress: null,
            log: new InlineProgress<string>(line =>
            {
                lock (logs)
                {
                    logs.Add(line);
                }
            }));

        Assert.Equal(WorkerCount.CpuAuto, result.WorkersUsed);
        Assert.Contains(
            logs,
            line => line.Contains($"Workers: {WorkerCount.CpuAuto} (Auto)", StringComparison.Ordinal));
        Assert.Contains(
            logs,
            line => line.Contains("CPU session: shared", StringComparison.Ordinal));
    }
}
