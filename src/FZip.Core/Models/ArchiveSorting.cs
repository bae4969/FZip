namespace FZip.Core.Models;

public enum ArchiveSortColumn
{
    Name,
    Type,
    Size,
    PackedSize,
    Modified
}

public interface ISortableArchiveRow
{
    string DisplayName { get; }
    string TypeLabel { get; }
    bool IsDirectory { get; }
    bool IsParentLink { get; }
    long Size { get; }
    long PackedSize { get; }
    DateTime? Modified { get; }
}

public static class ArchiveRowSorter
{
    public static string GetFileTypeLabel(string fileName, bool isDirectory, bool isParentLink, bool korean)
    {
        if (isParentLink) return string.Empty;
        if (isDirectory) return korean ? "폴더" : "Folder";

        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(ext) || ext == ".")
            return korean ? "파일" : "File";

        return ext.TrimStart('.').ToUpperInvariant();
    }

    public static List<T> Sort<T>(IEnumerable<T> items, ArchiveSortColumn column, bool ascending)
        where T : ISortableArchiveRow
    {
        var list = items.ToList();
        list.Sort((a, b) => Compare(a, b, column, ascending));
        return list;
    }

    public static int Compare<T>(T a, T b, ArchiveSortColumn column, bool ascending)
        where T : ISortableArchiveRow
    {
        // Always keep ".." parent link pinned at the top
        if (a.IsParentLink != b.IsParentLink)
            return a.IsParentLink ? -1 : 1;

        // Keep folders grouped above files regardless of sort direction
        if (a.IsDirectory != b.IsDirectory)
            return a.IsDirectory ? -1 : 1;

        int cmp = column switch
        {
            ArchiveSortColumn.Name => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase),
            ArchiveSortColumn.Type => string.Compare(a.TypeLabel, b.TypeLabel, StringComparison.OrdinalIgnoreCase),
            ArchiveSortColumn.Size => a.Size.CompareTo(b.Size),
            ArchiveSortColumn.PackedSize => a.PackedSize.CompareTo(b.PackedSize),
            ArchiveSortColumn.Modified => Nullable.Compare(a.Modified, b.Modified),
            _ => 0
        };

        if (cmp == 0)
            cmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);

        return ascending ? cmp : -cmp;
    }
}
