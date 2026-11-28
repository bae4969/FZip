using FZip.Core.Models;
using Xunit;

namespace FZip.Tests;

public sealed class ArchiveSortingTests
{
    private sealed record Row(
        string DisplayName,
        bool IsDirectory = false,
        bool IsParentLink = false,
        long Size = 0,
        long PackedSize = 0,
        DateTime? Modified = null) : ISortableArchiveRow
    {
        public string TypeLabel => ArchiveRowSorter.GetFileTypeLabel(DisplayName, IsDirectory, IsParentLink, korean: true);
    }

    [Fact]
    public void SortByType_AscendingAndDescending_KeepsParentAndFoldersPinned()
    {
        var items = new[]
        {
            new Row("notes.txt", Size: 100),
            new Row("photo.png", Size: 500),
            new Row("docs", IsDirectory: true),
            new Row("report.pdf", Size: 300),
            new Row("..", IsDirectory: true, IsParentLink: true),
            new Row("archive.zip", Size: 900),
            new Row("assets", IsDirectory: true)
        };

        var asc = ArchiveRowSorter.Sort(items, ArchiveSortColumn.Type, ascending: true);
        Assert.Equal("..", asc[0].DisplayName);
        Assert.True(asc[1].IsDirectory && asc[2].IsDirectory);
        Assert.Equal(new[] { "PDF", "PNG", "TXT", "ZIP" }, asc.Skip(3).Select(r => r.TypeLabel).ToArray());

        var desc = ArchiveRowSorter.Sort(items, ArchiveSortColumn.Type, ascending: false);
        Assert.Equal("..", desc[0].DisplayName);
        Assert.True(desc[1].IsDirectory && desc[2].IsDirectory);
        Assert.Equal(new[] { "ZIP", "TXT", "PNG", "PDF" }, desc.Skip(3).Select(r => r.TypeLabel).ToArray());
    }

    [Fact]
    public void SortBySize_Descending_SortsLargestFirst()
    {
        var items = new[]
        {
            new Row("small.txt", Size: 10),
            new Row("large.bin", Size: 9000),
            new Row("mid.pdf", Size: 500)
        };

        var sorted = ArchiveRowSorter.Sort(items, ArchiveSortColumn.Size, ascending: false);
        Assert.Equal(new[] { "large.bin", "mid.pdf", "small.txt" }, sorted.Select(r => r.DisplayName).ToArray());
    }

    [Fact]
    public void FileTypeLabel_HandlesNoExtensionAndFolders()
    {
        Assert.Equal("폴더", ArchiveRowSorter.GetFileTypeLabel("src", isDirectory: true, isParentLink: false, korean: true));
        Assert.Equal("Folder", ArchiveRowSorter.GetFileTypeLabel("src", isDirectory: true, isParentLink: false, korean: false));
        Assert.Equal("PDF", ArchiveRowSorter.GetFileTypeLabel("sample.pdf", isDirectory: false, isParentLink: false, korean: true));
        Assert.Equal("파일", ArchiveRowSorter.GetFileTypeLabel("README", isDirectory: false, isParentLink: false, korean: true));
        Assert.Equal("File", ArchiveRowSorter.GetFileTypeLabel("README", isDirectory: false, isParentLink: false, korean: false));
    }
}
