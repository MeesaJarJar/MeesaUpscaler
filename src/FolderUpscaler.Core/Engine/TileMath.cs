namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Geometry for fixed-size, overlapped model tiles.
/// </summary>
internal static class TileMath
{
    /// <summary>Size of the useful (non-padding) tile region.</summary>
    public const int CoreTileSize = 192;

    /// <summary>Context padding on every side of a core tile.</summary>
    public const int Padding = 16;

    /// <summary>Fixed model input size (192 + 2 * 16).</summary>
    public const int ModelTileSize = CoreTileSize + (2 * Padding); // 224

    /// <summary>Native model upscale factor.</summary>
    public const int ModelScale = 4;

    /// <summary>Fixed model output size.</summary>
    public const int ModelOutputSize = ModelTileSize * ModelScale; // 896

    /// <summary>
    /// Reflects <paramref name="index"/> into the range [0, <paramref name="length"/>-1]
    /// without repeating the edge pixel. Works for a length of one.
    /// </summary>
    public static int Reflect(int index, int length)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Length must be positive.");
        }

        if (length == 1)
        {
            return 0;
        }

        int period = 2 * (length - 1);
        int wrapped = index % period;
        if (wrapped < 0)
        {
            wrapped += period;
        }

        return wrapped < length ? wrapped : period - wrapped;
    }

    /// <summary>
    /// Gets the number of core tiles needed to cover <paramref name="length"/> pixels.
    /// </summary>
    public static int TileCount(int length)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Length must be positive.");
        }

        return (length + CoreTileSize - 1) / CoreTileSize;
    }

    /// <summary>
    /// Plans all core tiles for an image, in row-major order.
    /// </summary>
    public static TilePlan[] PlanTiles(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        var tiles = new List<TilePlan>(
            TileCount(width) * TileCount(height));

        for (int y = 0; y < height; y += CoreTileSize)
        {
            int coreHeight = Math.Min(CoreTileSize, height - y);
            for (int x = 0; x < width; x += CoreTileSize)
            {
                int coreWidth = Math.Min(CoreTileSize, width - x);
                tiles.Add(new TilePlan(x, y, coreWidth, coreHeight));
            }
        }

        return tiles.ToArray();
    }

    /// <summary>
    /// Fills <paramref name="destination"/> with source coordinates for one axis of a padded tile.
    /// </summary>
    public static void BuildAxisMap(int origin, int length, Span<int> destination)
    {
        if (destination.Length != ModelTileSize)
        {
            throw new ArgumentException($"Axis map must have {ModelTileSize} entries.", nameof(destination));
        }

        for (int i = 0; i < ModelTileSize; i++)
        {
            destination[i] = Reflect(origin + i - Padding, length);
        }
    }
}

/// <summary>
/// Position and useful size of one core tile.
/// </summary>
internal readonly record struct TilePlan(int X, int Y, int CoreWidth, int CoreHeight);
