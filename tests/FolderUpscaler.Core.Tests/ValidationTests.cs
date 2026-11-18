using FolderUpscaler.Core;
using Xunit;

namespace FolderUpscaler.Core.Tests;

[Collection(EngineCollection.Name)]
public sealed class ValidationTests
{
    private readonly EngineFixture _fixture;

    public ValidationTests(EngineFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void MissingInputFolder_ThrowsBeforeWork()
    {
        using var temp = new TempDirectory("validation-missing-input");
        var request = new BatchRequest
        {
            InputFolder = Path.Combine(temp.Path, "does-not-exist"),
            OutputFolder = Path.Combine(temp.Path, "out"),
        };

        Assert.Throws<DirectoryNotFoundException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(request); });
    }

    [Fact]
    public void EmptyOutputFolder_Throws()
    {
        using var temp = new TempDirectory("validation-empty-output");
        string input = temp.CreateSubdirectory("in");
        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = "   ",
        };

        Assert.Throws<ArgumentException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(request); });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(-4)]
    public void InvalidScale_Throws(int scale)
    {
        using var temp = new TempDirectory("validation-scale");
        string input = temp.CreateSubdirectory("in");
        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "out"),
            Scale = scale,
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(request); });
    }

    [Fact]
    public void SameInputAndOutputFolder_ThrowsCaseInsensitively()
    {
        using var temp = new TempDirectory("validation-same");
        string input = temp.CreateSubdirectory("Photos");
        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = Path.Combine(temp.Path, "PHOTOS"),
        };

        Assert.Throws<ArgumentException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(request); });
    }

    [Fact]
    public void OutputPathThatIsAFile_Throws()
    {
        using var temp = new TempDirectory("validation-file-output");
        string input = temp.CreateSubdirectory("in");
        string outputFile = Path.Combine(temp.Path, "out.txt");
        File.WriteAllText(outputFile, "not a folder");

        var request = new BatchRequest
        {
            InputFolder = input,
            OutputFolder = outputFile,
        };

        Assert.Throws<IOException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(request); });
    }

    [Fact]
    public void DisposedEngine_ThrowsObjectDisposed()
    {
        using var temp = new TempDirectory("validation-disposed");
        string input = temp.CreateSubdirectory("in");
        var engine = new FolderUpscalerEngine();
        engine.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () =>
            {
                _ = engine.UpscaleFolderAsync(new BatchRequest
                {
                    InputFolder = input,
                    OutputFolder = Path.Combine(temp.Path, "out"),
                });
            });
    }

    [Fact]
    public void NullRequest_ThrowsArgumentNull()
    {
        Assert.Throws<ArgumentNullException>(
            () => { _ = _fixture.Engine.UpscaleFolderAsync(null!); });
    }
}
