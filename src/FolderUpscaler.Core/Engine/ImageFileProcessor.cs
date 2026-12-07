using SixLabors.ImageSharp;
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
/// Decodes one source image, validates it, and writes a finished result atomically.
/// Pixel work is owned by an <c>IUpscaleBackend</c>; this type only handles decode and save.
/// </summary>
internal static class ImageFileProcessor
{
    internal const long MaxOutputPixels = 250_000_000;
    private const long WarnOutputPixels = 120_000_000;

    /// <summary>
    /// Decodes and validates a source image. The caller owns the returned image.
    /// </summary>
    public static Image<Rgba32> Decode(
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

        Image<Rgba32> source = Image.Load<Rgba32>(
            new DecoderOptions { MaxFrames = 2 },
            sourceStream);

        try
        {
            // Limit decoding to two frames: enough to detect animations and multi-page files
            // without paying to decode an arbitrarily long animation.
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

            return source;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Copies metadata from the source to the finished output and saves it atomically next to the
    /// destination, carrying the source timestamp.
    /// </summary>
    public static FileProcessingInfo Save(
        Image<Rgba32> source,
        Image<Rgba32> output,
        BatchFile file)
    {
        CopyMetadata(source, output);
        SaveAtomically(output, file);

        return new FileProcessingInfo(
            source.Width,
            source.Height,
            output.Width,
            output.Height);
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
}

/// <summary>
/// Source and destination dimensions of one processed file.
/// </summary>
internal readonly record struct FileProcessingInfo(
    int SourceWidth,
    int SourceHeight,
    int OutputWidth,
    int OutputHeight);
