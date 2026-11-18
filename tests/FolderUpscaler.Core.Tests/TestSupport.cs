using FolderUpscaler.Core;
using Xunit;

namespace FolderUpscaler.Core.Tests;

/// <summary>
/// Invokes the callback synchronously instead of posting to the captured synchronization context.
/// </summary>
internal sealed class InlineProgress<T>(Action<T> callback) : IProgress<T>
{
    public void Report(T value) => callback(value);
}

/// <summary>
/// Isolated scratch directory below the approved temp root.
/// </summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string label)
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "opencode",
            "FolderUpscalerTests",
            $"{label}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string CreateSubdirectory(string relativePath)
    {
        string fullPath = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    public void Dispose()
    {
        if (Environment.GetEnvironmentVariable("FOLDERUPSCALER_KEEP_TEST_OUTPUT") == "1")
        {
            return;
        }

        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// Shared engine so the 67 MB model and session are created only once for the whole suite.
/// </summary>
public sealed class EngineFixture : IDisposable
{
    public FolderUpscalerEngine Engine { get; } = new();

    public void Dispose() => Engine.Dispose();
}

[CollectionDefinition(Name)]
public sealed class EngineCollection : ICollectionFixture<EngineFixture>
{
    public const string Name = "UpscalerEngine";
}
