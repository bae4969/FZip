using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FZip.Core.Encoding;
using FZip.Core.Models;

namespace FZip.Core.Engine;

public sealed partial class ArchiveService
{
    public static readonly string[] SupportedExtensions =
    [
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz2",
        ".xz", ".txz", ".zst", ".tzst", ".iso", ".cab", ".lzma", ".arj",
        ".lzh", ".cbz", ".cbr", ".001"
    ];

    private static readonly string[] CompoundTarExtensions =
    [
        ".tar.gz", ".tgz", ".tar.bz2", ".tbz2", ".tar.xz", ".txz", ".tar.zst", ".tzst"
    ];

    private readonly string? _customSevenZipPath;

    public ArchiveService(string? customSevenZipPath = null)
    {
        _customSevenZipPath = customSevenZipPath;
    }

    public static bool IsSupportedArchive(string path)
    {
        var ext = Path.GetExtension(path);
        return SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsCompoundTarArchive(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var ext in CompoundTarExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string GetCleanArchiveBaseName(string archivePath)
    {
        var fileName = Path.GetFileName(archivePath);
        var cleaned = MultiPartSuffixRegex().Replace(fileName, "");
        if (string.IsNullOrWhiteSpace(cleaned))
            cleaned = Path.GetFileNameWithoutExtension(archivePath);
        return string.IsNullOrWhiteSpace(cleaned) ? "Archive" : cleaned;
    }

    /// <summary>
    /// Computes the "Smart Extract" (알아서 풀기) destination directory:
    /// - If the archive root contains a single root folder (or single root file), extract directly into parentDir (no duplicate wrapper folder).
    /// - If multiple files/folders are directly listed at the archive root, create a subfolder named after the archive and extract there.
    /// - Normalizes Linux tar "./" prefixes so "./a.txt", "./b.txt" are correctly recognized as multiple root items.
    /// </summary>
    public static string ResolveSmartExtractDirectory(string archivePath, IReadOnlyList<ArchiveEntry> entries)
    {
        var parentDir = Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Environment.CurrentDirectory;
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            var norm = NormalizeEntryPath(entry.NormalizedPath);
            if (string.IsNullOrEmpty(norm)) continue;
            var slash = norm.IndexOf('/');
            var top = slash >= 0 ? norm[..slash] : norm;
            if (string.IsNullOrEmpty(top) || top == ".") continue;
            roots.Add(top);
            if (roots.Count > 1) break;
        }

        if (roots.Count == 1)
            return parentDir;

        var subFolder = GetCleanArchiveBaseName(archivePath);
        return Path.Combine(parentDir, subFolder);
    }

    public static string ResolveSubFolderExtractDirectory(string archivePath)
    {
        var parentDir = Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Environment.CurrentDirectory;
        return Path.Combine(parentDir, GetCleanArchiveBaseName(archivePath));
    }

    public async Task<ArchiveInfo> ListArchiveAsync(
        string archivePath,
        string? password = null,
        int? codePageOverride = null,
        CancellationToken ct = default)
    {
        var info = await ListSingleStageAsync(archivePath, password, codePageOverride, ct);

        // Transparently unwrap 2-stage tar archives (.tar.gz, .tgz, .tar.xz, .tar.bz2, .tar.zst)
        if (ShouldUnwrapInnerTar(archivePath, info.Entries))
        {
            var innerTar = await EnsureInnerTarExtractedAsync(archivePath, ct);
            if (innerTar != null)
            {
                var innerInfo = await ListSingleStageAsync(innerTar, password: null, codePageOverride: null, ct);
                return innerInfo with
                {
                    FilePath = archivePath,
                    ResolvedInnerArchivePath = innerTar,
                    EncodingDisplayName = "TAR (UTF-8)"
                };
            }
        }

        return info;
    }

    public async Task<string> ExtractAsync(
        string archivePath,
        ExtractMode mode,
        string? customDestination = null,
        IReadOnlyList<string>? selectedEntries = null,
        string? password = null,
        int? codePageOverride = null,
        Func<FileConflictInfo, Task<ConflictDecision>>? onConflict = null,
        IProgress<ProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var info = await ListArchiveAsync(archivePath, password, codePageOverride, ct);
        var effectiveArchive = info.ResolvedInnerArchivePath ?? archivePath;
        var effectiveCodePage = info.ResolvedInnerArchivePath != null ? null : info.DetectedCodePage;

        string destinationDir = mode switch
        {
            ExtractMode.Smart => ResolveSmartExtractDirectory(archivePath, info.Entries),
            ExtractMode.Here => Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? Environment.CurrentDirectory,
            ExtractMode.SubFolder => ResolveSubFolderExtractDirectory(archivePath),
            ExtractMode.CustomDirectory when !string.IsNullOrWhiteSpace(customDestination) => customDestination,
            _ => ResolveSubFolderExtractDirectory(archivePath)
        };

        Directory.CreateDirectory(destinationDir);

        bool hasAnyConflict = HasPotentialConflict(destinationDir, info.Entries, selectedEntries);
        var rawSelection = selectedEntries is { Count: > 0 }
            ? ResolveRawEntryPaths(info.Entries, selectedEntries)
            : null;
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);

        if (!hasAnyConflict || onConflict == null)
        {
            await RunExtractDirectAsync(sevenZip, effectiveArchive, destinationDir, effectiveCodePage,
                rawSelection, password, overwriteAll: onConflict == null, progress, ct);
            return destinationDir;
        }

        // Conflict-aware atomic staging on the same volume for O(1) File.Move
        var stagingDir = Path.Combine(destinationDir, $".fzip_tmp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        try
        {
            await RunExtractDirectAsync(sevenZip, effectiveArchive, stagingDir, effectiveCodePage,
                rawSelection, password, overwriteAll: true, progress, ct);

            await MergeStagedFilesAsync(stagingDir, destinationDir, onConflict, progress, ct);
            return destinationDir;
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    /// <summary>
    /// Synchronously extracts selected archive entries using already-parsed <see cref="ArchiveInfo"/>
    /// without re-listing the archive. Intended for OLE delayed drag-out right before DRAGDROP_S_DROP.
    /// </summary>
    public void ExtractEntriesDirect(
        ArchiveInfo archiveInfo,
        string destinationDir,
        IReadOnlyList<string> selectedNormalizedPaths,
        string? password = null,
        CancellationToken ct = default)
    {
        if (selectedNormalizedPaths.Count == 0)
            return;

        Directory.CreateDirectory(destinationDir);
        var effectiveArchive = archiveInfo.ResolvedInnerArchivePath ?? archiveInfo.FilePath;
        if (archiveInfo.ResolvedInnerArchivePath != null && !File.Exists(effectiveArchive))
        {
            var reExtracted = EnsureInnerTarExtractedAsync(archiveInfo.FilePath, ct).GetAwaiter().GetResult();
            effectiveArchive = reExtracted ?? archiveInfo.FilePath;
        }
        var effectiveCodePage = archiveInfo.ResolvedInnerArchivePath != null ? null : archiveInfo.DetectedCodePage;
        var rawSelection = ResolveRawEntryPaths(archiveInfo.Entries, selectedNormalizedPaths);
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);

        var listFile = Path.Combine(Path.GetTempPath(), $"fzip_drag_{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(listFile, rawSelection, new UTF8Encoding(false));

            var args = new List<string>
            {
                "x",
                $"-o{destinationDir}",
                "-aoa",
                "-sccUTF-8",
                "-scsUTF-8",
                "-y"
            };

            if (IsZipLike(effectiveArchive) && effectiveCodePage.HasValue)
                args.Add($"-mcp={effectiveCodePage.Value}");

            args.Add(string.IsNullOrEmpty(password) ? "-p" : $"-p{password}");
            args.Add(effectiveArchive);
            args.Add($"@{listFile}");

            using var proc = CreateSevenZipProcess(sevenZip, args);
            proc.Start();

            using var reg = ct.Register(() => TryKill(proc));
            var stdoutTask = Task.Run(() => proc.StandardOutput.ReadToEnd());
            var stderrTask = Task.Run(() => proc.StandardError.ReadToEnd());
            proc.WaitForExit();
            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();

            if (proc.ExitCode != 0)
            {
                if (SevenZipOutputParser.IsPasswordError(stdout, stderr))
                    throw new ArchivePasswordRequiredException("Password required or incorrect password.");
                throw new ArchiveOperationException(
                    string.IsNullOrWhiteSpace(stderr) ? stdout : stderr, proc.ExitCode);
            }

            ClearReadOnlyAttributesInDirectory(destinationDir);
        }
        finally
        {
            try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
        }
    }

    public static List<string> ResolveRawEntryPaths(
        IReadOnlyList<ArchiveEntry> entries,
        IReadOnlyList<string> selectedNormalizedPaths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawSel in selectedNormalizedPaths)
        {
            var sel = NormalizeEntryPath(rawSel).Trim('/');
            if (string.IsNullOrEmpty(sel))
                continue;

            bool matched = false;
            var folderPrefix = sel + "/";
            foreach (var entry in entries)
            {
                var norm = NormalizeEntryPath(entry.NormalizedPath).Trim('/');
                if (norm.Equals(sel, StringComparison.OrdinalIgnoreCase) ||
                    norm.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    matched = true;
                    if (seen.Add(entry.FullPath))
                        result.Add(entry.FullPath);
                }
            }

            if (!matched && seen.Add(sel))
                result.Add(sel);
        }

        return result;
    }

    public async Task<string> ExtractSingleEntryToTempAsync(
        string archivePath,
        string entryFullPath,
        string? password = null,
        int? codePageOverride = null,
        CancellationToken ct = default)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "FZip_Preview", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);

        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);

        string effectiveArchive = archivePath;
        int? codePage = null;
        if (IsCompoundTarArchive(archivePath))
        {
            var innerTar = await EnsureInnerTarExtractedAsync(archivePath, ct);
            if (innerTar != null)
                effectiveArchive = innerTar;
        }
        else
        {
            var encResult = codePageOverride.HasValue
                ? new ZipEncodingResult(codePageOverride.Value, $"CP{codePageOverride.Value}", false)
                : ZipEncodingDetector.Detect(archivePath);
            codePage = encResult.CodePage;
        }

        await RunExtractDirectAsync(sevenZip, effectiveArchive, tempRoot, codePage,
            [entryFullPath], password, overwriteAll: true, progress: null, ct);

        var candidate = Path.Combine(tempRoot, NormalizeEntryPath(entryFullPath).Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(candidate))
            return candidate;

        var firstFile = Directory.GetFiles(tempRoot, "*", SearchOption.AllDirectories).FirstOrDefault();
        return firstFile ?? throw new FileNotFoundException("Extracted file not found.", entryFullPath);
    }

    public async Task CompressAsync(
        IReadOnlyList<string> sourcePaths,
        CompressOptions options,
        IProgress<ProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        if (sourcePaths.Count == 0)
            throw new ArgumentException("At least one input file or folder is required.", nameof(sourcePaths));

        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);
        var outDir = Path.GetDirectoryName(Path.GetFullPath(options.OutputPath));
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var listFile = Path.Combine(Path.GetTempPath(), $"fzip_list_{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(listFile, sourcePaths, new UTF8Encoding(false), ct);

            if (options.Format == ArchiveFormat.TarGz)
            {
                await CompressTarGzAsync(sevenZip, sourcePaths, listFile, options, progress, ct);
                return;
            }

            if (options.Format == ArchiveFormat.Tar)
            {
                DeleteExistingFileIfPresent(options.OutputPath);
                var tarArgs = new List<string>
                {
                    "a", "-ttar", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-y",
                    options.OutputPath,
                    $"@{listFile}"
                };
                await WithSourcePrewarmAsync(sourcePaths,
                    () => RunSevenZipWithProgressAsync(sevenZip, tarArgs, progress, ct), ct);
                return;
            }

            if (string.IsNullOrWhiteSpace(options.SplitVolumeSize))
                DeleteExistingFileIfPresent(options.OutputPath);

            var args = new List<string>
            {
                "a",
                options.Format == ArchiveFormat.SevenZip ? "-t7z" : "-tzip",
                $"-mx={Math.Clamp(options.CompressionLevel, 0, 9)}",
                "-mmt=on",
                "-sccUTF-8",
                "-scsUTF-8",
                "-bsp1",
                "-y"
            };

            if (options.Format == ArchiveFormat.Zip)
                args.Add("-mcu=on");

            if (!string.IsNullOrEmpty(options.Password))
            {
                args.Add($"-p{options.Password}");
                if (options.Format == ArchiveFormat.SevenZip && options.EncryptHeaders)
                    args.Add("-mhe=on");
            }

            if (!string.IsNullOrWhiteSpace(options.SplitVolumeSize))
            {
                var vol = options.SplitVolumeSize.Trim();
                args.Add($"-v{vol}");
            }

            args.Add(options.OutputPath);
            args.Add($"@{listFile}");

            await WithSourcePrewarmAsync(sourcePaths,
                () => RunSevenZipWithProgressAsync(sevenZip, args, progress, ct), ct);
        }
        finally
        {
            try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
        }
    }

    private static async Task CompressTarGzAsync(
        string sevenZip,
        IReadOnlyList<string> sourcePaths,
        string listFile,
        CompressOptions options,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "FZip_TarBuild", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var baseName = GetCleanArchiveBaseName(options.OutputPath);
            var tempTar = Path.Combine(tempDir, baseName + ".tar");

            var stage1Progress = progress == null
                ? null
                : new Progress<ProgressReport>(r => progress.Report(r with { Percent = r.Percent * 0.5 }));

            var tarArgs = new List<string>
            {
                "a", "-ttar", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-y",
                tempTar,
                $"@{listFile}"
            };
            await WithSourcePrewarmAsync(sourcePaths,
                () => RunSevenZipWithProgressAsync(sevenZip, tarArgs, stage1Progress, ct), ct);

            DeleteExistingFileIfPresent(options.OutputPath);

            var stage2Progress = progress == null
                ? null
                : new Progress<ProgressReport>(r => progress.Report(r with { Percent = 50.0 + r.Percent * 0.5 }));

            var gzArgs = new List<string>
            {
                "a", "-tgzip",
                $"-mx={Math.Clamp(options.CompressionLevel, 0, 9)}",
                "-sccUTF-8", "-bsp1", "-y",
                options.OutputPath,
                tempTar
            };
            await RunSevenZipWithProgressAsync(sevenZip, gzArgs, stage2Progress, ct);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    public async Task AddFilesToArchiveAsync(
        string archivePath,
        IReadOnlyList<string> sourcePaths,
        string? password = null,
        string? targetFolder = null,
        int? codePageOverride = null,
        Func<FileConflictInfo, Task<ConflictDecision>>? onConflict = null,
        IProgress<ProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        if (sourcePaths.Count == 0)
            return;

        var fullArchivePath = Path.GetFullPath(archivePath);
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);
        var folderPrefix = string.IsNullOrWhiteSpace(targetFolder)
            ? string.Empty
            : NormalizeEntryPath(targetFolder).Trim('/');

        ArchiveInfo? existingInfo = null;
        if (File.Exists(fullArchivePath))
            existingInfo = await ListArchiveAsync(fullArchivePath, password, codePageOverride, ct);

        var existingFiles = new Dictionary<string, ArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        if (existingInfo != null)
        {
            foreach (var entry in existingInfo.Entries)
            {
                if (entry.IsDirectory) continue;
                var norm = NormalizeEntryPath(entry.NormalizedPath).Trim('/');
                if (!string.IsNullOrEmpty(norm))
                    existingFiles[norm] = entry;
            }
        }

        // Flatten incoming files & empty directories into their planned archive-relative paths
        var plannedFiles = new List<(string SourceFile, string ArchiveRelPath)>();
        var plannedEmptyDirs = new List<string>();
        var reservedPaths = new HashSet<string>(existingFiles.Keys, StringComparer.OrdinalIgnoreCase);
        var rawEntriesToDelete = new List<string>();
        var rawEntriesToDeleteSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ConflictAction? applyAllAction = null;
        bool hasRenameOrPartialSkip = false;
        bool isZip = IsZipLike(fullArchivePath);
        bool archiveUsesNonUtf8CodePage = isZip && existingInfo?.DetectedCodePage is int cp && cp != 65001;

        foreach (var rawSrc in sourcePaths)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(rawSrc))
            {
                var relPath = CombineArchivePath(folderPrefix, Path.GetFileName(rawSrc));
                if (!await ResolveIncomingFileAsync(rawSrc, relPath))
                    hasRenameOrPartialSkip = true;
            }
            else if (Directory.Exists(rawSrc))
            {
                var dirName = Path.GetFileName(rawSrc.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var dirArchivePrefix = CombineArchivePath(folderPrefix, dirName);
                var subFiles = Directory.GetFiles(rawSrc, "*", SearchOption.AllDirectories);
                if (subFiles.Length == 0)
                {
                    plannedEmptyDirs.Add(dirArchivePrefix);
                    continue;
                }

                foreach (var subFile in subFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var relFromDir = Path.GetRelativePath(rawSrc, subFile).Replace('\\', '/');
                    var relPath = CombineArchivePath(dirArchivePrefix, relFromDir);
                    if (!await ResolveIncomingFileAsync(subFile, relPath))
                        hasRenameOrPartialSkip = true;
                }

                foreach (var subDir in Directory.GetDirectories(rawSrc, "*", SearchOption.AllDirectories))
                {
                    if (Directory.GetFileSystemEntries(subDir).Length == 0)
                    {
                        var relFromDir = Path.GetRelativePath(rawSrc, subDir).Replace('\\', '/');
                        plannedEmptyDirs.Add(CombineArchivePath(dirArchivePrefix, relFromDir));
                    }
                }
            }
        }

        if (plannedFiles.Count == 0 && plannedEmptyDirs.Count == 0)
            return;

        // Delete existing entries whose raw path/casing/prefix/encoding differs so overwrite never leaves duplicates
        if (rawEntriesToDelete.Count > 0)
        {
            await DeleteEntriesAsync(
                fullArchivePath,
                rawEntriesToDelete,
                password,
                codePage: archiveUsesNonUtf8CodePage ? existingInfo?.DetectedCodePage : null,
                progress: null,
                ct: ct);
        }

        // Fast path: adding directly at root without renames or partial skips avoids staging copies
        bool canUseFastPath = string.IsNullOrEmpty(folderPrefix) && !hasRenameOrPartialSkip;
        var listFile = Path.Combine(Path.GetTempPath(), $"fzip_add_{Guid.NewGuid():N}.txt");
        string? stageDir = null;
        try
        {
            var args = new List<string> { "a", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-y" };
            if (isZip) args.Add("-mcu=on");
            if (!string.IsNullOrEmpty(password)) args.Add($"-p{password}");
            args.Add(fullArchivePath);

            if (canUseFastPath)
            {
                await File.WriteAllLinesAsync(listFile, sourcePaths, new UTF8Encoding(false), ct);
                args.Add($"@{listFile}");
                await WithSourcePrewarmAsync(sourcePaths,
                    () => RunSevenZipWithProgressAsync(sevenZip, args, progress, ct), ct);
            }
            else
            {
                stageDir = Path.Combine(Path.GetTempPath(), "FZip_AddStage", Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(stageDir);

                var stageRelEntries = new List<string>();
                await WithSourcePrewarmAsync(plannedFiles.Select(f => f.SourceFile), () =>
                {
                    foreach (var (srcFile, archiveRel) in plannedFiles)
                    {
                        ct.ThrowIfCancellationRequested();
                        var osRel = archiveRel.Replace('/', Path.DirectorySeparatorChar);
                        var stagedTarget = Path.Combine(stageDir, osRel);
                        var parent = Path.GetDirectoryName(stagedTarget);
                        if (!string.IsNullOrEmpty(parent))
                            Directory.CreateDirectory(parent);

                        File.Copy(srcFile, stagedTarget, overwrite: true);
                        ClearReadOnlyAttribute(stagedTarget);
                        stageRelEntries.Add(osRel);
                    }
                    return Task.CompletedTask;
                }, ct);

                foreach (var emptyDir in plannedEmptyDirs)
                {
                    var osRel = emptyDir.Replace('/', Path.DirectorySeparatorChar);
                    Directory.CreateDirectory(Path.Combine(stageDir, osRel));
                    stageRelEntries.Add(osRel);
                }

                await File.WriteAllLinesAsync(listFile, stageRelEntries, new UTF8Encoding(false), ct);
                args.Add($"@{listFile}");
                await WithSourcePrewarmAsync([stageDir],
                    () => RunSevenZipWithProgressAsync(sevenZip, args, progress, ct, workingDirectory: stageDir), ct);
            }
        }
        finally
        {
            try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
            if (stageDir != null)
                TryDeleteDirectory(stageDir);
        }

        async Task<bool> ResolveIncomingFileAsync(string srcFile, string targetArchiveRel)
        {
            if (existingFiles.TryGetValue(targetArchiveRel, out var existingEntry))
            {
                ConflictAction action;
                if (onConflict == null)
                {
                    action = ConflictAction.Overwrite;
                }
                else if (applyAllAction.HasValue)
                {
                    action = applyAllAction.Value;
                }
                else
                {
                    var incomingFi = new FileInfo(srcFile);
                    var decision = await onConflict(new FileConflictInfo(
                        targetArchiveRel,
                        targetArchiveRel,
                        existingEntry.Size,
                        existingEntry.Modified ?? DateTime.MinValue,
                        incomingFi.Length,
                        incomingFi.LastWriteTime));
                    action = decision.Action;
                    if (decision.ApplyToAll && action != ConflictAction.Cancel)
                        applyAllAction = action;
                }

                switch (action)
                {
                    case ConflictAction.Overwrite:
                    {
                        var existingRawNorm = existingEntry.FullPath.Replace('\\', '/');
                        bool needsPreDelete = archiveUsesNonUtf8CodePage
                            || !string.Equals(existingRawNorm, targetArchiveRel, StringComparison.Ordinal);
                        if (needsPreDelete && rawEntriesToDeleteSet.Add(existingEntry.FullPath))
                            rawEntriesToDelete.Add(existingEntry.FullPath);

                        plannedFiles.Add((srcFile, targetArchiveRel));
                        reservedPaths.Add(targetArchiveRel);
                        return true;
                    }
                    case ConflictAction.Skip:
                        return false;
                    case ConflictAction.Rename:
                    {
                        var uniqueRel = GenerateUniqueArchivePath(targetArchiveRel, reservedPaths);
                        plannedFiles.Add((srcFile, uniqueRel));
                        reservedPaths.Add(uniqueRel);
                        return false;
                    }
                    case ConflictAction.Cancel:
                        throw new OperationCanceledException("Cancelled by user during archive conflict.");
                }
            }

            plannedFiles.Add((srcFile, targetArchiveRel));
            reservedPaths.Add(targetArchiveRel);
            return true;
        }
    }

    public async Task DeleteEntriesAsync(
        string archivePath,
        IReadOnlyList<string> entryPaths,
        string? password = null,
        IProgress<ProgressReport>? progress = null,
        CancellationToken ct = default,
        int? codePage = null)
    {
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);
        var listFile = Path.Combine(Path.GetTempPath(), $"fzip_del_{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(listFile, entryPaths, new UTF8Encoding(false), ct);
            var args = new List<string> { "d", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-y" };
            if (IsZipLike(archivePath) && codePage.HasValue) args.Add($"-mcp={codePage.Value}");
            if (!string.IsNullOrEmpty(password)) args.Add($"-p{password}");
            args.Add(archivePath);
            args.Add($"@{listFile}");
            await RunSevenZipWithProgressAsync(sevenZip, args, progress, ct);
        }
        finally
        {
            try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
        }
    }

    private static string CombineArchivePath(params string[] parts)
    {
        var nonEmpty = parts
            .Select(p => p.Replace('\\', '/').Trim('/'))
            .Where(p => !string.IsNullOrEmpty(p));
        return string.Join("/", nonEmpty);
    }

    private static string GenerateUniqueArchivePath(string archiveRelPath, HashSet<string> reservedPaths)
    {
        var slash = archiveRelPath.LastIndexOf('/');
        var dir = slash >= 0 ? archiveRelPath[..slash] : string.Empty;
        var fileName = slash >= 0 ? archiveRelPath[(slash + 1)..] : archiveRelPath;
        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);

        for (int i = 2; i < 10000; i++)
        {
            var candidate = CombineArchivePath(dir, $"{name} ({i}){ext}");
            if (!reservedPaths.Contains(candidate))
                return candidate;
        }
        return CombineArchivePath(dir, $"{name}_{Guid.NewGuid():N}{ext}");
    }

    public static string GenerateUniqueFilePath(string existingPath)
    {
        var dir = Path.GetDirectoryName(existingPath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(existingPath);
        var ext = Path.GetExtension(existingPath);

        for (int i = 2; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }
        return Path.Combine(dir, $"{name}_{Guid.NewGuid():N}{ext}");
    }

    public static string NormalizeEntryPath(string path)
    {
        var norm = path.Replace('\\', '/').Trim();
        while (norm.StartsWith("./", StringComparison.Ordinal))
            norm = norm[2..];
        norm = norm.TrimStart('/');
        return norm == "." ? string.Empty : norm;
    }

    private async Task<ArchiveInfo> ListSingleStageAsync(
        string archivePath,
        string? password,
        int? codePageOverride,
        CancellationToken ct)
    {
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);
        var encResult = codePageOverride.HasValue
            ? new ZipEncodingResult(codePageOverride.Value, $"CP{codePageOverride.Value}", false)
            : ZipEncodingDetector.Detect(archivePath);

        var args = new List<string> { "l", "-slt", "-sccUTF-8", "-y" };
        if (IsZipLike(archivePath) && encResult.CodePage.HasValue)
            args.Add($"-mcp={encResult.CodePage.Value}");

        args.Add(string.IsNullOrEmpty(password) ? "-p" : $"-p{password}");
        args.Add(archivePath);

        var (exitCode, stdout, stderr) = await RunSevenZipCaptureAsync(sevenZip, args, ct);
        if (exitCode != 0)
        {
            if (SevenZipOutputParser.IsPasswordError(stdout, stderr))
                throw new ArchivePasswordRequiredException("Password required or incorrect password.");
            throw new ArchiveOperationException(
                string.IsNullOrWhiteSpace(stderr) ? stdout : stderr, exitCode);
        }

        var entries = SevenZipOutputParser.ParseSltListing(stdout);
        return new ArchiveInfo
        {
            FilePath = archivePath,
            Entries = entries,
            DetectedCodePage = encResult.CodePage,
            EncodingDisplayName = encResult.DisplayName
        };
    }

    private static bool ShouldUnwrapInnerTar(string archivePath, IReadOnlyList<ArchiveEntry> entries)
    {
        if (entries.Count != 1 || entries[0].IsDirectory)
            return false;

        if (IsCompoundTarArchive(archivePath))
            return true;

        return entries[0].Name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> EnsureInnerTarExtractedAsync(string archivePath, CancellationToken ct)
    {
        var fi = new FileInfo(archivePath);
        var keyRaw = $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(keyRaw)))[..16];

        var stageDir = Path.Combine(Path.GetTempPath(), "FZip_TarStage", hash);
        if (Directory.Exists(stageDir))
        {
            var existing = Directory.GetFiles(stageDir, "*", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (existing != null)
                return existing;
        }

        Directory.CreateDirectory(stageDir);
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);
        await RunExtractDirectAsync(sevenZip, archivePath, stageDir, detectedCodePage: null,
            selectedEntries: null, password: null, overwriteAll: true, progress: null, ct);

        return Directory.GetFiles(stageDir, "*", SearchOption.TopDirectoryOnly).FirstOrDefault();
    }

    private async Task RunExtractDirectAsync(
        string sevenZip,
        string archivePath,
        string destinationDir,
        int? detectedCodePage,
        IReadOnlyList<string>? selectedEntries,
        string? password,
        bool overwriteAll,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        string? listFile = null;
        try
        {
            var args = new List<string>
            {
                "x",
                $"-o{destinationDir}",
                overwriteAll ? "-aoa" : "-aos",
                "-sccUTF-8",
                "-scsUTF-8",
                "-bsp1",
                "-y"
            };

            if (IsZipLike(archivePath) && detectedCodePage.HasValue)
                args.Add($"-mcp={detectedCodePage.Value}");

            args.Add(string.IsNullOrEmpty(password) ? "-p" : $"-p{password}");
            args.Add(archivePath);

            if (selectedEntries is { Count: > 0 })
            {
                listFile = Path.Combine(Path.GetTempPath(), $"fzip_sel_{Guid.NewGuid():N}.txt");
                await File.WriteAllLinesAsync(listFile, selectedEntries, new UTF8Encoding(false), ct);
                args.Add($"@{listFile}");
            }

            await RunSevenZipWithProgressAsync(sevenZip, args, progress, ct);
        }
        finally
        {
            if (listFile != null)
            {
                try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
            }
        }
    }

    private static bool HasPotentialConflict(
        string destinationDir,
        IReadOnlyList<ArchiveEntry> entries,
        IReadOnlyList<string>? selectedEntries)
    {
        HashSet<string>? selectedSet = selectedEntries is { Count: > 0 }
            ? new HashSet<string>(selectedEntries.Select(s => NormalizeEntryPath(s).Trim('/')), StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var entry in entries)
        {
            if (entry.IsDirectory) continue;
            var norm = NormalizeEntryPath(entry.NormalizedPath).Trim('/');
            if (string.IsNullOrEmpty(norm)) continue;
            if (selectedSet != null && !IsSelectedMatch(norm, selectedSet))
                continue;

            var targetPath = Path.Combine(destinationDir, norm.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(targetPath))
                return true;
        }
        return false;
    }

    private static bool IsSelectedMatch(string normPath, HashSet<string> selectedSet)
    {
        if (selectedSet.Contains(normPath)) return true;
        foreach (var sel in selectedSet)
        {
            if (normPath.StartsWith(sel + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task MergeStagedFilesAsync(
        string stagingDir,
        string destinationDir,
        Func<FileConflictInfo, Task<ConflictDecision>> onConflict,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        var destFullRoot = Path.GetFullPath(destinationDir);
        if (!destFullRoot.EndsWith(Path.DirectorySeparatorChar))
            destFullRoot += Path.DirectorySeparatorChar;

        foreach (var dir in Directory.GetDirectories(stagingDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(stagingDir, dir);
            var targetSubDir = Path.GetFullPath(Path.Combine(destinationDir, rel));
            if (!targetSubDir.StartsWith(destFullRoot, StringComparison.OrdinalIgnoreCase))
                continue;
            Directory.CreateDirectory(targetSubDir);
        }

        var files = Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories);
        ConflictAction? applyAllAction = null;

        for (int i = 0; i < files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stagedFile = files[i];
            var rel = Path.GetRelativePath(stagingDir, stagedFile);
            var targetFile = Path.GetFullPath(Path.Combine(destinationDir, rel));

            if (!targetFile.StartsWith(destFullRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            var parent = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            if (!File.Exists(targetFile))
            {
                File.Move(stagedFile, targetFile);
            }
            else
            {
                ConflictAction action;
                if (applyAllAction.HasValue)
                {
                    action = applyAllAction.Value;
                }
                else
                {
                    var existingFi = new FileInfo(targetFile);
                    var incomingFi = new FileInfo(stagedFile);
                    var decision = await onConflict(new FileConflictInfo(
                        rel, targetFile,
                        existingFi.Length, existingFi.LastWriteTime,
                        incomingFi.Length, incomingFi.LastWriteTime));
                    action = decision.Action;
                    if (decision.ApplyToAll && action != ConflictAction.Cancel)
                        applyAllAction = action;
                }

                switch (action)
                {
                    case ConflictAction.Overwrite:
                        ClearReadOnlyAttribute(targetFile);
                        File.Move(stagedFile, targetFile, overwrite: true);
                        break;
                    case ConflictAction.Skip:
                        File.Delete(stagedFile);
                        break;
                    case ConflictAction.Rename:
                        var uniquePath = GenerateUniqueFilePath(targetFile);
                        File.Move(stagedFile, uniquePath);
                        break;
                    case ConflictAction.Cancel:
                        throw new OperationCanceledException("Cancelled by user during file conflict.");
                }
            }

            if (files.Length > 0)
            {
                double pct = 85.0 + (15.0 * (i + 1) / files.Length);
                progress?.Report(new ProgressReport(pct, rel, "Moving files..."));
            }
        }
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunSevenZipCaptureAsync(
        string sevenZip,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        using var proc = CreateSevenZipProcess(sevenZip, args);
        proc.Start();

        using var reg = ct.Register(() => TryKill(proc));
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);

        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }

    /// <summary>
    /// Runs <paramref name="work"/> while opening the source files in parallel in the background.
    /// 7-Zip opens inputs one at a time, and the first open of a file can take milliseconds (on-access
    /// antivirus scan), which starves its encoder threads when there are many small files.
    /// Best effort: unreadable files are skipped here and reported by 7-Zip itself.
    /// </summary>
    private static async Task WithSourcePrewarmAsync(IEnumerable<string> sources, Func<Task> work, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = cts.Token;
        var files = EnumerateSourceFiles(sources).GetEnumerator();

        // Dedicated threads: blocking opens must not starve the thread pool that pumps 7-Zip's output.
        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount, 8, 32))
            .Select(_ => Task.Factory.StartNew(
                Prewarm, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))
            .ToArray();
        try
        {
            await work();
        }
        finally
        {
            cts.Cancel();
            // Bounded wait so that an open stuck on slow network/cloud storage cannot block completion or cancel.
            await Task.WhenAny(Task.WhenAll(workers), Task.Delay(TimeSpan.FromSeconds(2)));
        }

        void Prewarm()
        {
            Span<byte> probe = stackalloc byte[1];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    string path;
                    lock (files)
                    {
                        if (!files.MoveNext()) return;
                        path = files.Current;
                    }

                    try
                    {
                        using var handle = File.OpenHandle(
                            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        RandomAccess.Read(handle, probe, 0);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                    }
                }
            }
            catch (Exception)
            {
                // Enumeration failed (e.g. folder removed meanwhile): prewarming is optional, 7-Zip decides.
            }
        }
    }

    private static IEnumerable<string> EnumerateSourceFiles(IEnumerable<string> sources)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var source in sources)
        {
            if (!Directory.Exists(source))
                yield return source;
            else
                foreach (var file in Directory.EnumerateFiles(source, "*", options))
                    yield return file;
        }
    }

    private static async Task RunSevenZipWithProgressAsync(
        string sevenZip,
        IReadOnlyList<string> args,
        IProgress<ProgressReport>? progress,
        CancellationToken ct,
        string? workingDirectory = null)
    {
        using var proc = CreateSevenZipProcess(sevenZip, args, workingDirectory);
        proc.Start();

        using var reg = ct.Register(() => TryKill(proc));
        var stderrBuilder = new StringBuilder();
        var stdoutTail = new StringBuilder();

        var stderrTask = Task.Run(async () =>
        {
            while (await proc.StandardError.ReadLineAsync(ct) is { } line)
                stderrBuilder.AppendLine(line);
        }, ct);

        var stdoutTask = Task.Run(async () =>
        {
            var buf = new char[512];
            var lineBuf = new StringBuilder();
            int read;
            while ((read = await proc.StandardOutput.ReadAsync(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < read; i++)
                {
                    char c = buf[i];
                    if (c == '\r' || c == '\n')
                    {
                        var text = lineBuf.ToString().Trim();
                        lineBuf.Clear();
                        if (string.IsNullOrEmpty(text)) continue;

                        if (SevenZipOutputParser.TryParseProgress(text, out var pct, out var item))
                        {
                            progress?.Report(new ProgressReport(pct, item, $"{pct:0}%"));
                        }
                        else if (stdoutTail.Length < 4096)
                        {
                            stdoutTail.AppendLine(text);
                        }
                    }
                    else
                    {
                        lineBuf.Append(c);
                    }
                }
            }
        }, ct);

        await Task.WhenAll(stdoutTask, stderrTask, proc.WaitForExitAsync(ct));

        if (proc.ExitCode != 0)
        {
            var stdoutStr = stdoutTail.ToString();
            var stderrStr = stderrBuilder.ToString();
            if (SevenZipOutputParser.IsPasswordError(stdoutStr, stderrStr))
                throw new ArchivePasswordRequiredException("Password required or incorrect password.");

            throw new ArchiveOperationException(
                string.IsNullOrWhiteSpace(stderrStr) ? stdoutStr : stderrStr, proc.ExitCode);
        }

        progress?.Report(new ProgressReport(100, string.Empty, "100%"));
    }

    private static Process CreateSevenZipProcess(
        string sevenZip,
        IReadOnlyList<string> args,
        string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = sevenZip,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        if (!string.IsNullOrEmpty(workingDirectory))
            psi.WorkingDirectory = workingDirectory;
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        return new Process { StartInfo = psi };
    }

    private static bool IsZipLike(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cbz", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryKill(Process proc)
    {
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static void DeleteExistingFileIfPresent(string path)
    {
        if (!File.Exists(path)) return;
        ClearReadOnlyAttribute(path);
        File.Delete(path);
    }

    public static void ClearReadOnlyAttribute(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch { }
    }

    public static void ClearReadOnlyAttributesInDirectory(string dirPath)
    {
        if (!Directory.Exists(dirPath)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
                ClearReadOnlyAttribute(file);
            foreach (var dir in Directory.EnumerateDirectories(dirPath, "*", SearchOption.AllDirectories))
                ClearReadOnlyAttribute(dir);
            ClearReadOnlyAttribute(dirPath);
        }
        catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                ClearReadOnlyAttributesInDirectory(path);
                Directory.Delete(path, recursive: true);
            }
        }
        catch { }
    }

    [GeneratedRegex(@"(\.tar\.(gz|bz2|xz|zst)|\.part\d+\.rar|\.(7z|zip)\.\d{3}|\.[A-Za-z0-9]{1,5})$", RegexOptions.IgnoreCase)]
    private static partial Regex MultiPartSuffixRegex();
}
