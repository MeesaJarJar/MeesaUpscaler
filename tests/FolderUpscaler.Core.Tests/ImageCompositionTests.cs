using FolderUpscaler.Core.Backends;
using FolderUpscaler.Core.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace FolderUpscaler.Core.Tests;

public sealed class ImageCompositionTests
{
    [Theory]
    [InlineData(4, 0, 0, 192, 192)]
    [InlineData(2, 0, 0, 192, 192)]
    [InlineData(3, 0, 0, 192, 192)]
    [InlineData(4, 192, 96, 100, 57)]
    [InlineData(2, 192, 0, 5, 192)]
    public void CopyCoreTile_CropsPaddingAndWritesAtScaledOffset(
        int scale,
        int tileX,
        int tileY,
        int coreWidth,
        int coreHeight)
    {
        int modelSize = TileMath.ModelTileSize * scale;
        int pad = TileMath.Padding * scale;

        using var modelTile = new Image<Rgba32>(modelSize, modelSize, new Rgba32(0, 255, 0));
        for (int y = pad; y < pad + (TileMath.CoreTileSize * scale); y++)
        {
            for (int x = pad; x < pad + (TileMath.CoreTileSize * scale); x++)
            {
                modelTile[x, y] = new Rgba32(255, 0, 0);
            }
        }

        int outputWidth = (tileX + coreWidth) * scale;
        int outputHeight = (tileY + coreHeight) * scale;
        using var output = new Image<Rgba32>(outputWidth, outputHeight, new Rgba32(0, 0, 255));

        EsrganBackend.CopyCoreTile(
            modelTile,
            output,
            new TilePlan(tileX, tileY, coreWidth, coreHeight),
            scale);

        for (int y = 0; y < outputHeight; y++)
        {
            for (int x = 0; x < outputWidth; x++)
            {
                bool insideCopy =
                    x >= tileX * scale &&
                    x < (tileX + coreWidth) * scale &&
                    y >= tileY * scale &&
                    y < (tileY + coreHeight) * scale;

                Rgba32 pixel = output[x, y];
                if (insideCopy)
                {
                    Assert.Equal(new Rgba32(255, 0, 0), pixel);
                }
                else
                {
                    Assert.Equal(new Rgba32(0, 0, 255), pixel);
                }
            }
        }
    }

    [Fact]
    public void CreateModelTileImage_ClampsRawOutput()
    {
        float[] data = new float[OnnxTileUpscaler.OutputElements];
        const int plane = TileMath.ModelOutputSize * TileMath.ModelOutputSize;

        data[0] = -5f;
        data[plane] = 2f;
        data[2 * plane] = 0.5f;
        data[1] = float.NaN;

        using Image<Rgba32> image = EsrganBackend.CreateModelTileImage(data);

        Assert.Equal(new Rgba32(0, 255, 128, 255), image[0, 0]);
        Assert.Equal(0, image[1, 0].B);
        Assert.Equal(255, image[1, 0].A);
    }
}
