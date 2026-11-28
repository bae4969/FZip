namespace FZip.Core.Models;

public sealed record ArchiveEntry
{
    public required string FullPath { get; init; }
    public string NormalizedPath => FullPath.Replace('\\', '/').TrimStart('/');
    public string Name
    {
        get
        {
            var trimmed = NormalizedPath.TrimEnd('/');
            var idx = trimmed.LastIndexOf('/');
            return idx >= 0 ? trimmed[(idx + 1)..] : trimmed;
        }
    }
    public string ParentFolder
    {
        get
        {
            var trimmed = NormalizedPath.TrimEnd('/');
            var idx = trimmed.LastIndexOf('/');
            return idx >= 0 ? trimmed[..idx] : string.Empty;
        }
    }
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public long PackedSize { get; init; }
    public DateTime? Modified { get; init; }
    public bool IsEncrypted { get; init; }
    public string? Attributes { get; init; }
}

public sealed record ArchiveInfo
{
    public required string FilePath { get; init; }
    public string? ResolvedInnerArchivePath { get; init; }
    public required IReadOnlyList<ArchiveEntry> Entries { get; init; }
    public int? DetectedCodePage { get; init; }
    public string EncodingDisplayName { get; init; } = "UTF-8";
    public bool HasEncryptedEntries => Entries.Any(e => e.IsEncrypted);
}

public enum ExtractMode
{
    Smart,
    Here,
    SubFolder,
    CustomDirectory
}

public enum ArchiveFormat
{
    Zip,
    SevenZip,
    TarGz,
    Tar
}

public sealed record CompressOptions
{
    public required string OutputPath { get; init; }
    public ArchiveFormat Format { get; init; } = ArchiveFormat.Zip;
    public int CompressionLevel { get; init; } = 5;
    public string? Password { get; init; }
    public bool EncryptHeaders { get; init; }
    public string? SplitVolumeSize { get; init; } // e.g. "25m", "100m", "4000m"
}

public sealed record ProgressReport(double Percent, string CurrentItem, string StatusText);

public enum ConflictAction
{
    Overwrite,
    Skip,
    Rename,
    Cancel
}

public sealed record FileConflictInfo(
    string RelativePath,
    string DestinationPath,
    long ExistingSize,
    DateTime ExistingModified,
    long IncomingSize,
    DateTime IncomingModified);

public sealed record ConflictDecision(ConflictAction Action, bool ApplyToAll);

public sealed class ArchivePasswordRequiredException : Exception
{
    public ArchivePasswordRequiredException(string message) : base(message) { }
}

public sealed class ArchiveOperationException : Exception
{
    public int ExitCode { get; }
    public ArchiveOperationException(string message, int exitCode = -1) : base(message)
    {
        ExitCode = exitCode;
    }
}
