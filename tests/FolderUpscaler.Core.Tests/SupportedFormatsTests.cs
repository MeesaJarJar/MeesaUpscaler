using FolderUpscaler.Core;
using Xunit;

namespace FolderUpscaler.Core.Tests;

public sealed class SupportedFormatsTests
{
    [Fact]
    public void Extensions_AreExactLowercaseList()
    {
        Assert.Equal(
            new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff" },
            SupportedFormats.Extensions);
    }

    [Theory]
    [InlineData("photo.png")]
    [InlineData("photo.PNG")]
    [InlineData("PHOTO.JpG")]
    [InlineData(@"C:\some folder\photo.JPEG")]
    [InlineData("a.webp")]
    [InlineData("a.BMP")]
    [InlineData("a.tif")]
    [InlineData("a.TIFF")]
    public void IsSupported_AcceptsSupportedExtensions_CaseInsensitively(string path)
    {
        Assert.True(SupportedFormats.IsSupported(path));
    }

    [Theory]
    [InlineData("animation.gif")]
    [InlineData("photo")]
    [InlineData("photo.png.txt")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\folder.png\file")]
    public void IsSupported_RejectsOtherPaths(string path)
    {
        Assert.False(SupportedFormats.IsSupported(path));
    }

    [Fact]
    public void IsSupported_RejectsNull()
    {
        Assert.False(SupportedFormats.IsSupported(null!));
    }
}
