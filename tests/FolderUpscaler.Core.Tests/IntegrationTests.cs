using FolderUpscaler.Core;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace FolderUpscaler.Core.Tests;

[Collection(EngineCollection.Name)]
public sealed class IntegrationTests
{
    private readonly EngineFixture _fixture;

    public IntegrationTests(EngineFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Scale_ProducesExactDimensionsAndPreservesTimestamp(int scale)
    {
        using var temp = new TempDirectory($"scale-{scale}");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        string source = Path.Combine(input, "tiny.png");
        TestImages.SaveGradientPng(source, 32, 32);

        using (var metadataImage = Image.Load<Rgba32>(source))
        {
            metadataImage.Metadata.HorizontalResolution = 300;
            metadataImage.Metadata.VerticalResolution = 300;
            metadataImage.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;
            metadataImage.Save(source);
        }

        DateTime timestamp = new(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, timestamp);

        var logs = new List<string>();
        BatchResult result = await RunAsync(
            input,
            output,
            scale,
            skipExisting: false,
            log: new InlineProgress<string>(logs.Add));

        Assert.False(result.Cancelled);
        Assert.False(result.UsedGpu);
        Assert.Equal(1, result.TotalFiles);
        Assert.Equal(1, result.ProcessedFiles);
        Assert.Equal(0, result.FailedFiles);

        string destination = Path.Combine(output, "tiny.png");
        Assert.True(File.Exists(destination));

        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal(32 * scale, image.Width);
        Assert.Equal(32 * scale, image.Height);
        Assert.Equal(300d, ToDpi(image.Metadata.HorizontalResolution, image.Metadata.ResolutionUnits), precision: 1);
        Assert.Equal(300d, ToDpi(image.Metadata.VerticalResolution, image.Metadata.ResolutionUnits), precision: 1);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(destination));
        Assert.Contains(logs, line => line.StartsWith("OK tiny.png (32x32 -> ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DownscaleToOriginal_ProducesSourceDimensions()
    {
        using var temp = new TempDirectory("downscale-original");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        string source = Path.Combine(input, "original.png");
        TestImages.SaveGradientPng(source, 48, 32);

        var logs = new List<string>();
        BatchResult result = await RunAsync(
            input,
            output,
            scale: 4,
            skipExisting: false,
            log: new InlineProgress<string>(logs.Add),
            downscaleToOriginal: true);

        Assert.Equal(1, result.ProcessedFiles);
        Assert.Equal(0, result.FailedFiles);

        string destination = Path.Combine(output, "original.png");
        Assert.True(File.Exists(destination));

        using var image = Image.Load<Rgba32>(destination);
        Assert.Equal(48, image.Width);
        Assert.Equal(32, image.Height);
        Assert.Contains(
            logs,
            line => line.Contains("original resolution", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(".png", "PNG")]
    [InlineData(".webp", "WEBP")]
    public async Task TransparentImage_KeepsAlphaAndDimensions(string extension, string formatName)
    {
        using var temp = new TempDirectory("alpha");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        string source = Path.Combine(input, "alpha" + extension);

        Func<int, int, Rgba32> pixels = (x, _) => x < 16
            ? new Rgba32(255, 0, 0, 0)
            : new Rgba32(0, 0, 255, 255);

        if (extension == ".png")
        {
            TestImages.SaveWithEncoder(source, 32, 32, pixels, new PngEncoder());
        }
        else
        {
            TestImages.SaveWithEncoder(source, 32, 32, pixels, new WebpEncoder { Quality = 95 });
        }

        BatchResult result = await RunAsync(input, output, scale: 2, skipExisting: false);

        Assert.Equal(1, result.ProcessedFiles);
        string destination = Path.Combine(output, "alpha" + extension);
        Assert.Equal(formatName, Image.DetectFormat(destination).Name, ignoreCase: true);

        using var image = Image.Load<Rgba32>(destination);

        Assert.Equal(64, image.Width);
        Assert.Equal(64, image.Height);
        Assert.Equal(0, image[0, 32].A);
        Assert.Equal(255, image[63, 32].A);
        Assert.True(image[63, 32].B > 180, $"Opaque side should stay blue, got {image[63, 32].B}.");
    }

    [Fact]
    public async Task FormatMatrix_NestedFoldersAndNonImages()
    {
        using var temp = new TempDirectory("formats");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");

        var expected = new List<(string RelativePath, string FormatName)>();

        for (int i = 0; i < TestImages.Formats.Length; i++)
        {
            (string extension, string formatName, Func<ImageEncoder> encoderFactory) = TestImages.Formats[i];
            string relativePath = i >= 5
                ? Path.Combine("nested", "deep", $"image{i}{extension}")
                : $"image{i}{extension}";

            TestImages.SaveWithEncoder(
                Path.Combine(input, relativePath),
                32,
                32,
                new Rgba32((byte)(30 + (i * 20)), 60, 120),
                encoderFactory());

            expected.Add((relativePath, formatName));
        }

        File.WriteAllText(Path.Combine(input, "notes.txt"), "not an image");
        File.WriteAllText(Path.Combine(input, "nested", "readme.md"), "also not an image");

        var progressUpdates = new List<BatchProgress>();
        var logs = new List<string>();

        BatchResult result = await RunAsync(
            input,
            output,
            scale: 2,
            skipExisting: false,
            progress: new InlineProgress<BatchProgress>(progressUpdates.Add),
            log: new InlineProgress<string>(logs.Add));

        Assert.False(result.Cancelled);
        Assert.Equal(TestImages.Formats.Length, result.TotalFiles);
        Assert.Equal(TestImages.Formats.Length, result.ProcessedFiles);
        Assert.Equal(0, result.SkippedFiles);
        Assert.Equal(0, result.FailedFiles);

        Assert.NotEmpty(progressUpdates);
        BatchProgress finalProgress = progressUpdates[^1];
        Assert.Equal(TestImages.Formats.Length, finalProgress.CompletedFiles);
        Assert.Equal(1d, finalProgress.OverallFraction, precision: 6);
        Assert.True(finalProgress.CurrentFile.Length > 0);
        Assert.False(Path.IsPathRooted(finalProgress.CurrentFile));

        for (int i = 1; i < progressUpdates.Count; i++)
        {
            Assert.True(
                progressUpdates[i].OverallFraction + 1e-9 >= progressUpdates[i - 1].OverallFraction,
                "Overall progress must not move backwards.");
        }

        Assert.All(
            progressUpdates,
            update => Assert.True(
                update.CompletedFiles == TestImages.Formats.Length || update.OverallFraction < 1d,
                "Overall progress reached 100% before every file was completed."));

        Assert.Contains(logs, line => line.StartsWith("Finished:", StringComparison.Ordinal));
        Assert.DoesNotContain(logs, line => line.StartsWith("FAILED", StringComparison.Ordinal));

        foreach ((string relativePath, string formatName) in expected)
        {
            string destination = Path.Combine(output, relativePath);
            Assert.True(File.Exists(destination), $"Missing output: {relativePath}");

            IImageFormat format = Image.DetectFormat(destination);
            Assert.Equal(formatName, format.Name, ignoreCase: true);

            using var image = Image.Load<Rgba32>(destination);
            Assert.Equal(64, image.Width);
            Assert.Equal(64, image.Height);
        }

        Assert.False(File.Exists(Path.Combine(output, "notes.txt")));
        Assert.False(File.Exists(Path.Combine(output, "nested", "readme.md")));
    }

    [Fact]
    public async Task ExifOrientation_IsAppliedBeforeUpscaling()
    {
        using var temp = new TempDirectory("orientation");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        string source = Path.Combine(input, "rotated.jpg");

        using (var image = new Image<Rgba32>(24, 16, new Rgba32(200, 50, 50)))
        {
            image.Metadata.ExifProfile = new ExifProfile();
            image.Metadata.ExifProfile.SetValue(ExifTag.Orientation, (ushort)6);
            image.Save(source, new JpegEncoder { Quality = 95 });
        }

        BatchResult result = await RunAsync(input, output, scale: 2, skipExisting: false);
        Assert.Equal(1, result.ProcessedFiles);

        using var outputImage = Image.Load<Rgba32>(Path.Combine(output, "rotated.jpg"));

        // Orientation 6 rotates the 24x16 source 90 degrees before scaling.
        Assert.Equal(32, outputImage.Width);
        Assert.Equal(48, outputImage.Height);
    }

    [Fact]
    public async Task EmptyFolder_ReturnsEmptyResultWithoutLoadingModel()
    {
        using var temp = new TempDirectory("empty");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");

        var logs = new List<string>();
        BatchResult result = await RunAsync(
            input,
            output,
            scale: 4,
            skipExisting: false,
            log: new InlineProgress<string>(logs.Add));

        Assert.Equal(0, result.TotalFiles);
        Assert.Equal(0, result.ProcessedFiles);
        Assert.False(result.UsedGpu);
        Assert.False(result.Cancelled);
        Assert.Contains(logs, line => line.Contains("no supported image files", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CorruptFile_FailsWithoutAbortingGoodFile()
    {
        using var temp = new TempDirectory("corrupt");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");

        TestImages.SavePng(Path.Combine(input, "good.png"), 16, 16, new Rgba32(10, 200, 30));
        File.WriteAllBytes(
            Path.Combine(input, "bad.png"),
            new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });

        var logs = new List<string>();
        BatchResult result = await RunAsync(
            input,
            output,
            scale: 2,
            skipExisting: false,
            log: new InlineProgress<string>(logs.Add));

        Assert.Equal(2, result.TotalFiles);
        Assert.Equal(1, result.ProcessedFiles);
        Assert.Equal(1, result.FailedFiles);
        Assert.True(File.Exists(Path.Combine(output, "good.png")));
        Assert.False(File.Exists(Path.Combine(output, "bad.png")));
        Assert.Contains(logs, line => line.StartsWith("FAILED bad.png:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SkipExisting_And_NestedOutputSubtreeAreNotScanned()
    {
        using var temp = new TempDirectory("skip-existing");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(input, "out");

        TestImages.SavePng(Path.Combine(input, "a.png"), 16, 16, new Rgba32(255, 128, 0));
        TestImages.SavePng(
            Path.Combine(input, "out", "b.png"),
            16,
            16,
            new Rgba32(0, 128, 255));

        string sentinelPath = Path.Combine(input, "out", "a.png");
        byte[] sentinel = { 42, 43, 44 };
        File.WriteAllBytes(sentinelPath, sentinel);

        var logs = new List<string>();
        BatchResult result = await RunAsync(
            input,
            output,
            scale: 2,
            skipExisting: true,
            log: new InlineProgress<string>(logs.Add));

        Assert.Equal(1, result.TotalFiles);
        Assert.Equal(1, result.SkippedFiles);
        Assert.Equal(0, result.ProcessedFiles);
        Assert.Equal(0, result.FailedFiles);
        Assert.Equal(sentinel, File.ReadAllBytes(sentinelPath));
        Assert.Contains(logs, line => line.Contains("already exist", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Cancellation_ReturnsCancelledResultAndLeavesNoPartialFile()
    {
        using var temp = new TempDirectory("cancel");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        TestImages.SavePng(Path.Combine(input, "cancel-me.png"), 32, 32, new Rgba32(90, 90, 90));

        using var cts = new CancellationTokenSource();
        var progress = new InlineProgress<BatchProgress>(update =>
        {
            if (update.CurrentFile.Length > 0)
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
            },
            progress,
            log: null,
            cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(0, result.ProcessedFiles);
        Assert.Equal(0, result.FailedFiles);
        Assert.Equal(1, result.TotalFiles);
        Assert.False(File.Exists(Path.Combine(output, "cancel-me.png")));

        if (Directory.Exists(output))
        {
            Assert.Empty(Directory.EnumerateFiles(output, "*.tmp", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task ConcurrentRun_ThrowsInvalidOperation()
    {
        using var temp = new TempDirectory("concurrent");
        string input = temp.CreateSubdirectory("in");
        TestImages.SavePng(Path.Combine(input, "one.png"), 16, 16, new Rgba32(1, 2, 3));

        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "out"),
            Scale = 2,
            UseGpu = false,
            SkipExisting = false,
        };

        Task<BatchResult> first = _fixture.Engine.UpscaleFolderAsync(request);

        Assert.Throws<InvalidOperationException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(request); });

        BatchResult result = await first;
        Assert.Equal(1, result.ProcessedFiles);
    }

    private Task<BatchResult> RunAsync(
        string input,
        string output,
        int scale,
        bool skipExisting,
        IProgress<BatchProgress>? progress = null,
        IProgress<string>? log = null,
        bool downscaleToOriginal = false)
    {
        return _fixture.Engine.UpscaleFolderAsync(
            new BatchRequest
            {
                InputFolder = input,
                OutputFolder = output,
                Scale = scale,
                DownscaleToOriginal = downscaleToOriginal,
                UseGpu = false,
                SkipExisting = skipExisting,
            },
            progress,
            log);
    }

    private static double ToDpi(double value, PixelResolutionUnit units) =>
        units switch
        {
            PixelResolutionUnit.PixelsPerMeter => value * 0.0254,
            PixelResolutionUnit.PixelsPerCentimeter => value * 2.54,
            _ => value,
        };
}
