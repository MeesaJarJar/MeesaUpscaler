using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;

namespace FolderUpscaler.Core.Tests;

internal static class TestImages
{
    public static readonly (string Extension, string FormatName, Func<ImageEncoder> Encoder)[] Formats =
    {
        (".png", "PNG", () => new PngEncoder()),
        (".jpg", "JPEG", () => new JpegEncoder { Quality = 92 }),
        (".jpeg", "JPEG", () => new JpegEncoder { Quality = 92 }),
        (".webp", "WEBP", () => new WebpEncoder { Quality = 92 }),
        (".bmp", "BMP", () => new BmpEncoder()),
        (".tif", "TIFF", () => new TiffEncoder()),
        (".tiff", "TIFF", () => new TiffEncoder()),
    };

    public static void SavePng(
        string path,
        int width,
        int height,
        Func<int, int, Rgba32> pixelFactory)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var image = new Image<Rgba32>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image[x, y] = pixelFactory(x, y);
            }
        }

        image.Save(path);
    }

    public static void SavePng(string path, int width, int height, Rgba32 color) =>
        SavePng(path, width, height, (_, _) => color);

    public static void SaveWithEncoder(
        string path,
        int width,
        int height,
        Rgba32 color,
        ImageEncoder encoder)
    {
        SaveWithEncoder(path, width, height, (_, _) => color, encoder);
    }

    public static void SaveWithEncoder(
        string path,
        int width,
        int height,
        Func<int, int, Rgba32> pixelFactory,
        ImageEncoder encoder)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var image = new Image<Rgba32>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image[x, y] = pixelFactory(x, y);
            }
        }

        image.Save(path, encoder);
    }

    public static void SaveGradientPng(string path, int width, int height)
    {
        SavePng(
            path,
            width,
            height,
            (x, y) => new Rgba32(
                (byte)(x * 255 / Math.Max(1, width - 1)),
                (byte)(y * 255 / Math.Max(1, height - 1)),
                (byte)((x + y) % 256)));
    }
}
