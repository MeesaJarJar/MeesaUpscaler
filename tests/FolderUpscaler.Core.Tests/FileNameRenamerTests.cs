using FolderUpscaler.Core.Engine;
using Xunit;

namespace FolderUpscaler.Core.Tests;

public sealed class FileNameRenamerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Create_WithoutPattern_ReturnsNull(string? pattern)
    {
        Assert.Null(FileNameRenamer.Create(pattern, "Photo"));
    }

    [Theory]
    [InlineData("^Item\\s+", "", "Item 0x12345.png", "0x12345.png")]
    [InlineData("\\s+", "", "Item 0x12345.png", "Item0x12345.png")]
    [InlineData("^Item", "Photo", "Item 0x12345.png", "Photo 0x12345.png")]
    [InlineData(
        "^Item (0x[0-9A-Fa-f]+)$",
        "Picture $1",
        "Item 0x12345.png",
        "Picture 0x12345.png")]
    public void Rename_AppliesPatternToBaseName(
        string pattern,
        string replacement,
        string input,
        string expected)
    {
        FileNameRenamer renamer = CreateRenamer(pattern, replacement);

        Assert.Equal(expected, renamer.Rename(input));
    }

    [Theory]
    [InlineData("Item.JPEG", "X.JPEG")]
    [InlineData("Item.webp", "X.webp")]
    public void Rename_PreservesExtensionCase(string input, string expected)
    {
        FileNameRenamer renamer = CreateRenamer("^Item", "X");

        Assert.Equal(expected, renamer.Rename(input));
    }

    [Fact]
    public void Rename_HiddenFileNameWithoutStem_IsUnchangedWhenPatternDoesNotMatch()
    {
        FileNameRenamer renamer = CreateRenamer("^Item", "Photo");

        Assert.Equal(".png", renamer.Rename(".png"));
    }

    [Fact]
    public void Create_InvalidPattern_ThrowsArgumentException()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(
            () => FileNameRenamer.Create("([", "X"));

        Assert.Contains("not a valid regular expression", ex.Message);
    }

    [Fact]
    public void Rename_InvalidCharacterInResult_Throws()
    {
        FileNameRenamer renamer = CreateRenamer("^.*$", "bad:name");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => renamer.Rename("Item.png"));

        Assert.Contains("Item.png", ex.Message);
        Assert.Contains("bad:name.png", ex.Message);
    }

    [Fact]
    public void Rename_EmptyResult_Throws()
    {
        FileNameRenamer renamer = CreateRenamer("^.*$", "");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => renamer.Rename("Item.png"));

        Assert.Contains("Item.png", ex.Message);
        Assert.Contains("empty", ex.Message);
    }

    [Fact]
    public void Rename_ReservedDeviceName_Throws()
    {
        FileNameRenamer renamer = CreateRenamer("^.*$", "CON");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => renamer.Rename("Item.png"));

        Assert.Contains("Item.png", ex.Message);
        Assert.Contains("CON.png", ex.Message);
        Assert.Contains("reserved", ex.Message);
    }

    [Fact]
    public void Rename_ReservedDeviceNameBeforeDot_Throws()
    {
        FileNameRenamer renamer = CreateRenamer("^.*$", "CON.foo");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => renamer.Rename("Item.png"));

        Assert.Contains("Item.png", ex.Message);
        Assert.Contains("CON.foo.png", ex.Message);
        Assert.Contains("reserved", ex.Message);
    }

    [Fact]
    public void Rename_ResultTooLong_Throws()
    {
        FileNameRenamer renamer = CreateRenamer("^.*$", new string('a', 252));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => renamer.Rename("Item.png"));

        Assert.Contains("Item.png", ex.Message);
        Assert.Contains("too long", ex.Message);
    }

    private static FileNameRenamer CreateRenamer(string pattern, string replacement)
    {
        return FileNameRenamer.Create(pattern, replacement)
               ?? throw new InvalidOperationException(
                   "Test setup requires an active filename renamer.");
    }
}
