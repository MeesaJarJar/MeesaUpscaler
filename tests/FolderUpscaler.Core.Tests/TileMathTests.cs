using FolderUpscaler.Core.Engine;
using Xunit;

namespace FolderUpscaler.Core.Tests;

public sealed class TileMathTests
{
    [Theory]
    [InlineData(0, 5, 0)]
    [InlineData(1, 5, 1)]
    [InlineData(4, 5, 4)]
    [InlineData(5, 5, 3)]
    [InlineData(6, 5, 2)]
    [InlineData(7, 5, 1)]
    [InlineData(8, 5, 0)]
    [InlineData(-1, 5, 1)]
    [InlineData(-2, 5, 2)]
    [InlineData(-6, 5, 2)]
    [InlineData(0, 1, 0)]
    [InlineData(-100, 1, 0)]
    [InlineData(100, 1, 0)]
    [InlineData(100, 2, 0)]
    [InlineData(101, 2, 1)]
    [InlineData(-1, 2, 1)]
    public void Reflect_MapsWithoutRepeatingTheEdge(int index, int length, int expected)
    {
        Assert.Equal(expected, TileMath.Reflect(index, length));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Reflect_RejectsNonPositiveLength(int length)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TileMath.Reflect(0, length));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(191, 1)]
    [InlineData(192, 1)]
    [InlineData(193, 2)]
    [InlineData(384, 2)]
    [InlineData(385, 3)]
    public void TileCount_UsesCeilingDivision(int length, int expected)
    {
        Assert.Equal(expected, TileMath.TileCount(length));
    }

    [Fact]
    public void PlanTiles_CoversImageWithCorrectEdgeSizes()
    {
        TilePlan[] tiles = TileMath.PlanTiles(400, 250);

        Assert.Equal(6, tiles.Length);
        Assert.Equal(new TilePlan(0, 0, 192, 192), tiles[0]);
        Assert.Equal(new TilePlan(192, 0, 192, 192), tiles[1]);
        Assert.Equal(new TilePlan(384, 0, 16, 192), tiles[2]);
        Assert.Equal(new TilePlan(0, 192, 192, 58), tiles[3]);
        Assert.Equal(new TilePlan(384, 192, 16, 58), tiles[5]);
    }

    [Fact]
    public void PlanTiles_HandlesSinglePixelImage()
    {
        TilePlan[] tiles = TileMath.PlanTiles(1, 1);

        TilePlan tile = Assert.Single(tiles);
        Assert.Equal(new TilePlan(0, 0, 1, 1), tile);
    }

    [Fact]
    public void BuildAxisMap_UsesReflectedCoordinates()
    {
        var map = new int[TileMath.ModelTileSize];
        TileMath.BuildAxisMap(0, 32, map);

        Assert.Equal(16, map[0]);
        Assert.Equal(0, map[TileMath.Padding]);
        Assert.Equal(15, map[TileMath.Padding + 15]);
        Assert.Equal(31, map[TileMath.Padding + 31]);
        Assert.Equal(30, map[TileMath.Padding + 32]);
        Assert.Equal(21, map[^1]);
    }

    [Fact]
    public void BuildAxisMap_HandlesOnePixelAxis()
    {
        var map = new int[TileMath.ModelTileSize];
        TileMath.BuildAxisMap(0, 1, map);

        Assert.All(map, value => Assert.Equal(0, value));
    }

    [Fact]
    public void BuildAxisMap_RejectsWrongDestinationLength()
    {
        Assert.Throws<ArgumentException>(() => TileMath.BuildAxisMap(0, 32, new int[10]));
    }
}
