namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Per-worker scratch buffers reused for every tile. A worker owns one instance at a time,
/// so input/output arrays are never shared across concurrent inference calls.
/// </summary>
internal sealed class TileBuffers
{
    public float[] Input { get; } = new float[OnnxTileUpscaler.InputElements];

    public float[] Output { get; } = new float[OnnxTileUpscaler.OutputElements];

    public int[] XMap { get; } = new int[TileMath.ModelTileSize];

    public int[] YMap { get; } = new int[TileMath.ModelTileSize];
}
