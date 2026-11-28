namespace FZip.Core.Models;

public enum ThemePreference
{
    Dark,
    Light,
    System
}

public sealed class AppSettings
{
    public ThemePreference Theme { get; set; } = ThemePreference.Dark;
    public string Language { get; set; } = "ko"; // "ko" or "en"
    public bool OpenFolderAfterExtract { get; set; } = false;
    public int? DefaultZipCodePage { get; set; } = null; // null = Auto-detect
    public string? CustomSevenZipPath { get; set; } = null; // Optional LGPL override
    public string LastExtractDirectory { get; set; } = string.Empty;
    public string LastCompressFormat { get; set; } = "zip";
    public int LastCompressionLevel { get; set; } = 5;
    public ArchiveSortColumn SortColumn { get; set; } = ArchiveSortColumn.Type;
    public bool SortAscending { get; set; } = true;
}
