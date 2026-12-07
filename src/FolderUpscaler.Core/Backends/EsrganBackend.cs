using FolderUpscaler.Core.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace FolderUpscaler.Core.Backends;

/// <summary>
/// Real-ESRGAN x4plus backend. Wraps the existing ONNX session pool and the fixed 192/16/224/896
/// tile geometry; the inference algorithm itself is unchanged.
/// </summary>
internal sealed class EsrganBackend : IUpscaleBackend
{
    internal const string DisplayNameValue = "Real-ESRGAN x4plus";

    private readonly OnnxTileUpscaler _upscaler;
    private readonly int _maxConcurrency;
    private readonly SemaphoreSlim _tileGate;
    private bool _disposed;

    private EsrganBackend(OnnxTileUpscaler upscaler, int maxConcurrency)
    {
        _upscaler = upscaler;
        _maxConcurrency = Math.Max(1, maxConcurrency);

        // Files run in parallel and each file may start up to _maxConcurrency tiles, so the
        // aggregate tile count would otherwise be workers x workers. This instance-wide gate
        // keeps concurrently executing tiles at the planned worker count while files still
        // decode and encode on their own threads.
        _tileGate = new SemaphoreSlim(_maxConcurrency, _maxConcurrency);
    }

    public string DisplayName => DisplayNameValue;

    public int NativeScale => TileMath.ModelScale;

    public bool UsesGpu => _upscaler.UsesGpu;

    public string ModeDescription => _upscaler.ModeDescription;

    public int MaxConcurrency => _maxConcurrency;

    /// <summary>Gets the number of inference sessions in the underlying pool.</summary>
    public int SessionCount => _upscaler.SessionCount;

    /// <summary>
    /// Creates the backend and its session pool. The pool is warmed during creation, so
    /// <see cref="Warmup"/> does no additional work.
    /// </summary>
    public static EsrganBackend Create(bool useGpu, int workers, Action<string>? log) =>
        new(OnnxTileUpscaler.Create(useGpu, workers, log), workers);

    public void Warmup(IProgress<string>? log)
    {
        // Sessions are created and warmed by OnnxTileUpscaler.Create.
    }

    public Image<Rgba32> Upscale(Image<Rgba32> source, int targetScale, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(source);

        if (targetScale is not (1 or 2 or 3 or 4))
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetScale),
                targetScale,
                "Target scale must be 1, 2, 3, or 4.");
        }

        ct.ThrowIfCancellationRequested();

        int width = source.Width;
        int height = source.Height;
        int outputWidth;
        int outputHeight;
        try
        {
            outputWidth = checked(width * targetScale);
            outputHeight = checked(height * targetScale);
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException(
                $"Image dimensions {width}x{height} cannot be scaled by {targetScale} without overflowing.");
        }

        var output = new Image<Rgba32>(outputWidth, outputHeight, new Rgba32(0, 0, 0, 255));

        try
        {
            TilePlan[] tiles = TileMath.PlanTiles(width, height);
            int degree = Math.Max(1, Math.Min(_maxConcurrency, tiles.Length));
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = degree,
                CancellationToken = ct,
            };

            Parallel.ForEach(
                tiles,
                options,
                static () => new TileBuffers(),
                (tile, _, buffers) =>
                {
                    ProcessTile(source, output, tile, buffers, targetScale, ct);
                    return buffers;
                },
                static _ => { });

            ApplySourceAlpha(source, output);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _tileGate.Dispose();
        _upscaler.Dispose();
    }

    private void ProcessTile(
        Image<Rgba32> source,
        Image<Rgba32> output,
        TilePlan tile,
        TileBuffers buffers,
        int scale,
        CancellationToken ct)
    {
        // Acquire the aggregate tile slot before anything else and release it after the result
        // is copied into the output. Wait(ct) throws without taking a permit when a tile is
        // skipped, so the finally never releases a permit that was not acquired. The slot is
        // always taken before the GPU lease / CPU session lock (inside RunTile), never while
        // holding them, so lock ordering is one-way and cannot deadlock.
        _tileGate.Wait(ct);

        try
        {
            EngineDiagnostics.TileStarted();

            try
            {
                ct.ThrowIfCancellationRequested();

                TileMath.BuildAxisMap(tile.X, source.Width, buffers.XMap);
                TileMath.BuildAxisMap(tile.Y, source.Height, buffers.YMap);
                FillModelInput(source, buffers.XMap, buffers.YMap, buffers.Input);
                _upscaler.RunTile(buffers.Input, buffers.Output);

                using Image<Rgba32> modelTile = CreateModelTileImage(buffers.Output);

                if (scale != TileMath.ModelScale)
                {
                    modelTile.Mutate(context => context.Resize(
                        new ResizeOptions
                        {
                            Size = new Size(
                                TileMath.ModelTileSize * scale,
                                TileMath.ModelTileSize * scale),
                            Sampler = KnownResamplers.Lanczos3,
                            Mode = ResizeMode.Stretch,
                        }));
                }

                // Tile regions are disjoint, but the output belongs to one file only. The lock keeps
                // ImageSharp access simple and avoids relying on its internal pixel-memory guarantees.
                lock (output)
                {
                    CopyCoreTile(modelTile, output, tile, scale);
                }
            }
            finally
            {
                EngineDiagnostics.TileFinished();
            }
        }
        finally
        {
            _tileGate.Release();
        }
    }

    /// <summary>
    /// Samples a 224x224 NCHW RGB tile from the source using reflected coordinates.
    /// </summary>
    internal static void FillModelInput(
        Image<Rgba32> source,
        ReadOnlySpan<int> xMap,
        ReadOnlySpan<int> yMap,
        Span<float> destination)
    {
        if (xMap.Length != TileMath.ModelTileSize || yMap.Length != TileMath.ModelTileSize)
        {
            throw new ArgumentException("Axis maps must have 224 entries.");
        }

        if (destination.Length != OnnxTileUpscaler.InputElements)
        {
            throw new ArgumentException(
                $"Destination must have {OnnxTileUpscaler.InputElements} elements.",
                nameof(destination));
        }

        const int tileSize = TileMath.ModelTileSize;
        int plane = tileSize * tileSize;

        for (int j = 0; j < tileSize; j++)
        {
            Span<Rgba32> sourceRow = source.DangerousGetPixelRowMemory(yMap[j]).Span;
            int rowOffset = j * tileSize;
            for (int i = 0; i < tileSize; i++)
            {
                Rgba32 pixel = sourceRow[xMap[i]];
                int index = rowOffset + i;
                destination[index] = pixel.R / 255f;
                destination[plane + index] = pixel.G / 255f;
                destination[(2 * plane) + index] = pixel.B / 255f;
            }
        }
    }

    /// <summary>
    /// Converts the raw model output into an opaque RGBA tile, clamping to [0,1].
    /// </summary>
    internal static Image<Rgba32> CreateModelTileImage(ReadOnlySpan<float> data)
    {
        const int size = TileMath.ModelOutputSize;
        int plane = size * size;

        if (data.Length != OnnxTileUpscaler.OutputElements)
        {
            throw new ArgumentException(
                $"Model output must have {OnnxTileUpscaler.OutputElements} elements.",
                nameof(data));
        }

        var image = new Image<Rgba32>(size, size);
        for (int y = 0; y < size; y++)
        {
            Span<Rgba32> row = image.DangerousGetPixelRowMemory(y).Span;
            int rowOffset = y * size;
            for (int x = 0; x < size; x++)
            {
                int index = rowOffset + x;
                row[x] = new Rgba32(
                    ToByte(data[index]),
                    ToByte(data[plane + index]),
                    ToByte(data[(2 * plane) + index]),
                    255);
            }
        }

        return image;
    }

    /// <summary>
    /// Copies the useful core of a model tile into the output image at the scaled tile offset.
    /// </summary>
    internal static void CopyCoreTile(
        Image<Rgba32> modelTile,
        Image<Rgba32> output,
        TilePlan tile,
        int scale)
    {
        int sourceX = TileMath.Padding * scale;
        int sourceY = TileMath.Padding * scale;
        int copyWidth = tile.CoreWidth * scale;
        int copyHeight = tile.CoreHeight * scale;
        int destinationX = tile.X * scale;
        int destinationY = tile.Y * scale;

        for (int row = 0; row < copyHeight; row++)
        {
            Span<Rgba32> sourceRow = modelTile
                .DangerousGetPixelRowMemory(sourceY + row)
                .Span
                .Slice(sourceX, copyWidth);

            Span<Rgba32> destinationRow = output
                .DangerousGetPixelRowMemory(destinationY + row)
                .Span
                .Slice(destinationX, copyWidth);

            sourceRow.CopyTo(destinationRow);
        }
    }

    private static void ApplySourceAlpha(Image<Rgba32> source, Image<Rgba32> output)
    {
        if (!HasTransparency(source))
        {
            return;
        }

        using var alpha = new Image<L8>(source.Width, source.Height);
        ExtractAlpha(source, alpha);
        alpha.Mutate(context => context.Resize(
            output.Width,
            output.Height,
            KnownResamplers.Lanczos3));
        ApplyAlpha(output, alpha);
    }

    private static bool HasTransparency(Image<Rgba32> image)
    {
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgba32> row = image.DangerousGetPixelRowMemory(y).Span;
            for (int x = 0; x < row.Length; x++)
            {
                if (row[x].A != 255)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void ExtractAlpha(Image<Rgba32> source, Image<L8> alpha)
    {
        for (int y = 0; y < source.Height; y++)
        {
            Span<Rgba32> sourceRow = source.DangerousGetPixelRowMemory(y).Span;
            Span<L8> alphaRow = alpha.DangerousGetPixelRowMemory(y).Span;
            for (int x = 0; x < sourceRow.Length; x++)
            {
                alphaRow[x] = new L8(sourceRow[x].A);
            }
        }
    }

    private static void ApplyAlpha(Image<Rgba32> output, Image<L8> alpha)
    {
        for (int y = 0; y < output.Height; y++)
        {
            Span<Rgba32> outputRow = output.DangerousGetPixelRowMemory(y).Span;
            Span<L8> alphaRow = alpha.DangerousGetPixelRowMemory(y).Span;
            for (int x = 0; x < outputRow.Length; x++)
            {
                Rgba32 pixel = outputRow[x];
                pixel.A = alphaRow[x].PackedValue;
                outputRow[x] = pixel;
            }
        }
    }

    private static byte ToByte(float value)
    {
        if (!(value > 0f))
        {
            return 0;
        }

        if (value >= 1f)
        {
            return 255;
        }

        return (byte)((value * 255f) + 0.5f);
    }
}
