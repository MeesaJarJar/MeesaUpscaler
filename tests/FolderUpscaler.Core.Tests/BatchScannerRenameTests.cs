using FolderUpscaler.Core.Engine;
using Xunit;

namespace FolderUpscaler.Core.Tests;

public sealed class BatchScannerRenameTests
{
    [Fact]
    public void Scan_RenamesBaseNames_KeepsSubdirectoriesAndExtensions()
    {
        using var temp = new TempDirectory("scanner-rename");
        string input = temp.CreateSubdirectory("in");
        string output = temp.CreateSubdirectory("out");
        CreateEmptyFile(Path.Combine(input, "Item 0x12345.png"));
        CreateEmptyFile(Path.Combine(input, "nested", "Item 0xABC.JPEG"));

        FileNameRenamer renamer = CreateRenamer("^Item\\s+", "");

        ScanResult result = BatchScanner.Scan(input, output, skipExisting: false, renamer);

        Assert.Equal(0, result.SkippedCount);
        Assert.Collection(
            result.Files,
            file =>
            {
                Assert.Equal("Item 0x12345.png", file.RelativePath);
                Assert.Equal("0x12345.png", file.DestinationRelativePath);
                Assert.Equal(
                    Path.Combine(output, "0x12345.png"),
                    file.DestinationPath);
            },
            file =>
            {
                Assert.Equal(
                    Path.Combine("nested", "Item 0xABC.JPEG"),
                    file.RelativePath);
                Assert.Equal(
                    Path.Combine("nested", "0xABC.JPEG"),
                    file.DestinationRelativePath);
                Assert.Equal(
                    Path.Combine(output, "nested", "0xABC.JPEG"),
                    file.DestinationPath);
            });
    }

    [Fact]
    public void Scan_SkipExisting_ChecksRenamedDestination()
    {
        using var temp = new TempDirectory("scanner-rename-skip");
        string input = temp.CreateSubdirectory("in");
        string output = temp.CreateSubdirectory("out");
        CreateEmptyFile(Path.Combine(input, "Item 0x12345.png"));
        CreateEmptyFile(Path.Combine(output, "0x12345.png"));

        FileNameRenamer renamer = CreateRenamer("^Item\\s+", "");

        ScanResult result = BatchScanner.Scan(input, output, skipExisting: true, renamer);

        Assert.Empty(result.Files);
        Assert.Equal(1, result.SkippedCount);
    }

    [Fact]
    public void Scan_DuplicateDestinations_ThrowsAndNamesBothInputs()
    {
        using var temp = new TempDirectory("scanner-rename-duplicate");
        string input = temp.CreateSubdirectory("in");
        string output = temp.CreateSubdirectory("out");
        CreateEmptyFile(Path.Combine(input, "a.png"));
        CreateEmptyFile(Path.Combine(input, "b.png"));

        FileNameRenamer renamer = CreateRenamer("^.*$", "same");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => BatchScanner.Scan(input, output, skipExisting: false, renamer));

        Assert.Contains("same.png", ex.Message);
        Assert.Contains("a.png", ex.Message);
        Assert.Contains("b.png", ex.Message);
        Assert.Contains("multiple input files", ex.Message);
    }

    [Fact]
    public void Scan_WithoutRenamer_LeavesNamesUnchanged()
    {
        using var temp = new TempDirectory("scanner-rename-none");
        string input = temp.CreateSubdirectory("in");
        string output = temp.CreateSubdirectory("out");
        CreateEmptyFile(Path.Combine(input, "Item 0x12345.png"));

        ScanResult result = BatchScanner.Scan(input, output, skipExisting: false);

        BatchFile file = Assert.Single(result.Files);
        Assert.Equal("Item 0x12345.png", file.RelativePath);
        Assert.Equal("Item 0x12345.png", file.DestinationRelativePath);
        Assert.Equal(
            Path.Combine(output, "Item 0x12345.png"),
            file.DestinationPath);
    }

    private static FileNameRenamer CreateRenamer(string pattern, string replacement)
    {
        return FileNameRenamer.Create(pattern, replacement)
               ?? throw new InvalidOperationException(
                   "Test setup requires an active filename renamer.");
    }

    private static void CreateEmptyFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Array.Empty<byte>());
    }
}
