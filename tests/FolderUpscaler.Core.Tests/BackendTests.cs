using FolderUpscaler.Core;
using FolderUpscaler.Core.Backends;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace FolderUpscaler.Core.Tests;

[Collection(EngineCollection.Name)]
public sealed class BackendTests
{
    [Fact]
    public async Task Kandinsky_WithMissingPython_FailsWithActionableInvalidOperation()
    {
        using var temp = new TempDirectory("kandinsky-missing-python");
        string input = temp.CreateSubdirectory("in");
        string output = Path.Combine(temp.Path, "out");
        TestImages.SavePng(Path.Combine(input, "one.png"), 16, 16, new Rgba32(1, 2, 3));

        // The script must exist so resolution reaches the python check; the interpreter must not.
        string script = Path.Combine(temp.Path, "server.py");
        File.WriteAllText(script, "# placeholder for a sidecar that will never run");
        string python = Path.Combine(temp.Path, "missing-python", "python.exe");

        string? previousPython = Environment.GetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_PYTHON");
        string? previousScript = Environment.GetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_SCRIPT");
        string? previousUrl = Environment.GetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_URL");
        string? previousModel = Environment.GetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_MODEL");

        try
        {
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_PYTHON", python);
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_SCRIPT", script);
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_URL", null);
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_MODEL", null);

            using var engine = new FolderUpscalerEngine();

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => engine.UpscaleFolderAsync(new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = output,
                    Scale = 2,
                    UseGpu = true,
                    SkipExisting = false,
                    Workers = 1,
                    Backend = BackendKind.Kandinsky,
                }));

            Assert.Contains("python", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(python, exception.Message, StringComparison.Ordinal);
            Assert.Contains("FOLDERUPSCALER_KANDINSKY_PYTHON", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_PYTHON", previousPython);
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_SCRIPT", previousScript);
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_URL", previousUrl);
            Environment.SetEnvironmentVariable("FOLDERUPSCALER_KANDINSKY_MODEL", previousModel);
        }
    }

    [Fact]
    public async Task Kandinsky_EmptyFolder_ReportsBackendWithoutStartingSidecar()
    {
        using var temp = new TempDirectory("kandinsky-empty");
        string input = temp.CreateSubdirectory("in");

        using var engine = new FolderUpscalerEngine();
        BatchResult result = await engine.UpscaleFolderAsync(new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "out"),
            Scale = 2,
            UseGpu = true,
            SkipExisting = false,
            Backend = BackendKind.Kandinsky,
        });

        Assert.Equal(0, result.TotalFiles);
        Assert.Equal(BackendKind.Kandinsky, result.Backend);
        Assert.Equal("Kandinsky ImageSR 2.0", result.BackendName);
        Assert.False(result.UsedGpu);
        Assert.False(result.Cancelled);
    }

    [Fact]
    public async Task Esrgan_EmptyFolder_ReportsRealEsrganDisplayName()
    {
        using var temp = new TempDirectory("esrgan-empty");
        string input = temp.CreateSubdirectory("in");

        using var engine = new FolderUpscalerEngine();
        BatchResult result = await engine.UpscaleFolderAsync(new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "out"),
            Scale = 2,
            UseGpu = false,
            SkipExisting = false,
        });

        Assert.Equal(BackendKind.Esrgan, result.Backend);
        Assert.Equal("Real-ESRGAN x4plus", result.BackendName);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(9)]
    public void Creativity_OutOfRange_ThrowsBeforeWork(int creativity)
    {
        using var temp = new TempDirectory("creativity-invalid");
        string input = temp.CreateSubdirectory("in");
        using var engine = new FolderUpscalerEngine();

        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "out"),
            Scale = 2,
            Creativity = creativity,
            Backend = BackendKind.Kandinsky,
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = engine.UpscaleFolderAsync(request); });
    }

    [Fact]
    public void UndefinedBackend_ThrowsBeforeWork()
    {
        using var temp = new TempDirectory("backend-invalid");
        string input = temp.CreateSubdirectory("in");
        using var engine = new FolderUpscalerEngine();

        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "out"),
            Scale = 2,
            Backend = (BackendKind)42,
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = engine.UpscaleFolderAsync(request); });
    }
}
