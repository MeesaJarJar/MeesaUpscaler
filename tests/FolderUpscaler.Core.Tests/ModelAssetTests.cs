using System.Security.Cryptography;
using FolderUpscaler.Core.Engine;
using Xunit;

namespace FolderUpscaler.Core.Tests;

public sealed class ModelAssetTests
{
    private const string ExpectedSha256 =
        "5C586662929CBC686C1A5C38D9C060DBDB4EA5863A1F7672B8C0761E6B89C033";

    [Fact]
    public void EmbeddedModel_HasExpectedLengthAndHash()
    {
        using Stream? stream = typeof(OnnxTileUpscaler).Assembly
            .GetManifestResourceStream(OnnxTileUpscaler.ModelResourceName);

        Assert.NotNull(stream);
        Assert.Equal(67_051_616L, stream.Length);

        using var sha256 = SHA256.Create();
        string hash = Convert.ToHexString(sha256.ComputeHash(stream));
        Assert.Equal(ExpectedSha256, hash);
    }
}
