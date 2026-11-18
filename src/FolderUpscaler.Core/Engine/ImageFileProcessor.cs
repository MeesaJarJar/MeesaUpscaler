using System.Diagnostics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Decodes one image, runs tiled Real-ESRGAN inference, and writes the result atomically.
/// Tile work is split into per-file state so many files and tiles can run concurrently.
/// </summary>
internal static class ImageFileProcessor
{
    internal const long MaxOutputPixels = 250_000_000;
    private const long WarnOutputPixels = 120_000_000;

    /// <summary>
    /// Decodes and validates a source image and allocates its output image.
    /// The returned job owns both images and must be disposed.
    /// </summary>
    public static ImageFileJob Open(
        BatchFile file,
        int scale,
        Action<string>? warn,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using FileStream sourceStream = new(
            file.SourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 1 << 16,
            FileOptions.SequentialScan);

        Image<Rgba32>? source = null;
        Image<Rgba32>? output = null;

        try
        {
            // Limit decoding to two frames: enough to detect animations and multi-page files
            // without paying to decode an arbitrarily long animation.
            source = Image.Load<Rgba32>(
                new DecoderOptions { MaxFrames = 2 },
                sourceStream);

            if (source.Frames.Count > 1)
            {
                throw new NotSupportedException(
                    $"Animated or multi-frame images are not supported ({source.Frames.Count} frames).");
            }

            source.Mutate(static context => context.AutoOrient());
            cancellationToken.ThrowIfCancellationRequested();

            int width = source.Width;
            int height = source.Height;

            int finalWidth;
            int finalHeight;
            try
            {
                finalWidth = checked(width * scale);
                finalHeight = checked(height * scale);
            }
            catch (OverflowException)
            {
                throw new InvalidOperationException(
                    $"Image dimensions {width}x{height} cannot be scaled by {scale} without overflowing.");
            }

            long finalPixels = (long)finalWidth * finalHeight;
            if (finalPixels > MaxOutputPixels)
            {
                throw new InvalidOperationException(
                    $"Output image would be {finalPixels:N0} pixels, which exceeds the " +
                    $"{MaxOutputPixels:N0}-pixel safety limit.");
            }

            if (finalPixels > WarnOutputPixels)
            {
                warn?.Invoke(
                    $"WARNING {file.RelativePath}: large output {finalWidth}x{finalHeight} " +
                    $"({finalPixels:N0} pixels). This may use a lot of memory.");
            }

            bool hasTransparency = HasTransparency(source);

            output = new Image<Rgba32>(
                finalWidth,
                finalHeight,
                new Rgba32(0, 0, 0, 255));

            TilePlan[] tiles = TileMath.PlanTiles(width, height);

            cancellationToken.ThrowIfCancellationRequested();

            var job = new ImageFileJob(
                file,
                source,
                output,
                tiles,
                hasTransparency,
                width,
                height,
                finalWidth,
                finalHeight,
                finalPixels);

            // Ownership transfers to the job.
            source = null;
            output = null;
            return job;
        }
        finally
        {
            source?.Dispose();
            output?.Dispose();
        }
    }

    /// <summary>
    /// Runs one tile for a file: build reflected maps, sample the source, infer, resize the
    /// native 4x tile when needed, and copy its core into the file's output image.
    /// </summary>
    public static void ProcessTile(
        ImageFileJob job,
        TilePlan tile,
        TileBuffers buffers,
        OnnxTileUpscaler upscaler,
        int scale)
    {
        TileMath.BuildAxisMap(tile.X, job.SourceWidth, buffers.XMap);
        TileMath.BuildAxisMap(tile.Y, job.SourceHeight, buffers.YMap);
        FillModelInput(job.Source, buffers.XMap, buffers.YMap, buffers.Input);
        upscaler.RunTile(buffers.Input, buffers.Output);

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

        // Tile regions are disjoint. The per-file lock keeps ImageSharp access simple and
        // avoids relying on its internal pixel-memory guarantees.
        lock (job.OutputLock)
        {
            CopyCoreTile(modelTile, job.Output, tile, scale);
        }
    }

    /// <summary>
    /// Applies alpha, copies metadata, and saves a fully tiled file atomically.
    /// Only called after every core tile for the file has been written.
    /// </summary>
    public static FileProcessingInfo FinishAndSave(ImageFileJob job, int scale)
    {
        lock (job.OutputLock)
        {
            if (job.HasTransparency)
            {
                using var alpha = new Image<L8>(job.SourceWidth, job.SourceHeight);
                ExtractAlpha(job.Source, alpha);
                alpha.Mutate(context => context.Resize(
                    job.OutputWidth,
                    job.OutputHeight,
                    KnownResamplers.Lanczos3));
                ApplyAlpha(job.Output, alpha);
            }

            CopyMetadata(job.Source, job.Output);
            SaveAtomically(job.Output, job.File);
        }

        return new FileProcessingInfo(
            job.SourceWidth,
            job.SourceHeight,
            job.OutputWidth,
            job.OutputHeight);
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

    private static void CopyMetadata(Image<Rgba32> source, Image<Rgba32> output)
    {
        ImageMetadata sourceMetadata = source.Metadata;
        ImageMetadata outputMetadata = output.Metadata;

        if (sourceMetadata.HorizontalResolution > 0 && sourceMetadata.VerticalResolution > 0)
        {
            outputMetadata.HorizontalResolution = sourceMetadata.HorizontalResolution;
            outputMetadata.VerticalResolution = sourceMetadata.VerticalResolution;
            outputMetadata.ResolutionUnits = sourceMetadata.ResolutionUnits;
        }

        if (sourceMetadata.IccProfile is { } iccProfile)
        {
            outputMetadata.IccProfile = iccProfile;
        }

        // EXIF is intentionally not copied. Pixels are auto-oriented during decode, so copying
        // an Orientation tag would rotate already-correct output in some viewers.
    }

    private static void SaveAtomically(Image<Rgba32> image, BatchFile file)
    {
        string? directory = Path.GetDirectoryName(file.DestinationPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidOperationException(
                $"Destination path has no directory: {file.DestinationPath}");
        }

        Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(
            directory,
            $".{Path.GetFileName(file.DestinationPath)}.{Guid.NewGuid():N}.tmp");

        bool moved = false;
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1 << 16,
                FileOptions.SequentialScan))
            {
                image.Save(stream, CreateEncoder(file.DestinationPath));
                stream.Flush(flushToDisk: true);
            }

            // Moving within the same directory keeps the temp file's timestamp and is atomic
            // enough that readers never observe a partially written image.
            File.SetLastWriteTimeUtc(tempPath, File.GetLastWriteTimeUtc(file.SourcePath));
            File.Move(tempPath, file.DestinationPath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup; the original failure is more useful to the caller.
                }
            }
        }
    }

    private static ImageEncoder CreateEncoder(string destinationPath) =>
        Path.GetExtension(destinationPath).ToLowerInvariant() switch
        {
            ".png" => new PngEncoder(),
            ".jpg" or ".jpeg" => new JpegEncoder { Quality = 95 },
            ".webp" => new WebpEncoder { Quality = 95 },
            ".bmp" => new BmpEncoder(),
            ".tif" or ".tiff" => new TiffEncoder { Compression = TiffCompression.Deflate },
            _ => throw new NotSupportedException(
                $"No encoder is configured for extension '{Path.GetExtension(destinationPath)}'."),
        };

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

/// <summary>
/// Mutable per-file state shared by concurrent tile workers.
/// </summary>
internal sealed class ImageFileJob : IDisposable
{
    private string? _failureMessage;
    private int _disposed;

    public ImageFileJob(
        BatchFile file,
        Image<Rgba32> source,
        Image<Rgba32> output,
        TilePlan[] tiles,
        bool hasTransparency,
        int sourceWidth,
        int sourceHeight,
        int outputWidth,
        int outputHeight,
        long outputPixels)
    {
        File = file;
        Source = source;
        Output = output;
        Tiles = tiles;
        HasTransparency = hasTransparency;
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        OutputWidth = outputWidth;
        OutputHeight = outputHeight;
        OutputPixels = outputPixels;
        RemainingTiles = tiles.Length;
        Watch = Stopwatch.StartNew();
    }

    public BatchFile File { get; }

    public Image<Rgba32> Source { get; }

    public Image<Rgba32> Output { get; }

    public TilePlan[] Tiles { get; }

    public bool HasTransparency { get; }

    public int SourceWidth { get; }

    public int SourceHeight { get; }

    public int OutputWidth { get; }

    public int OutputHeight { get; }

    public long OutputPixels { get; }

    public object OutputLock { get; } = new();

    public Stopwatch Watch { get; }

    public int RemainingTiles;

    public int TilesDone;

    public int Failed;

    public int Finalized;

    public string? FailureMessage => Volatile.Read(ref _failureMessage);

    public void SetFailureMessage(string message) =>
        Interlocked.CompareExchange(ref _failureMessage, message, null);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Source.Dispose();
        Output.Dispose();
    }
}

/// <summary>
/// Source and destination dimensions of one processed file.
/// </summary>
internal readonly record struct FileProcessingInfo(
    int SourceWidth,
    int SourceHeight,
    int OutputWidth,
    int OutputHeight);
