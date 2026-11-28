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
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);

        if (!hasAnyConflict || onConflict == null)
        {
            await RunExtractDirectAsync(sevenZip, effectiveArchive, destinationDir, effectiveCodePage,
                selectedEntries, password, overwriteAll: onConflict == null, progress, ct);
            return destinationDir;
        }

        // Conflict-aware atomic staging on the same volume for O(1) File.Move
        var stagingDir = Path.Combine(destinationDir, $".fzip_tmp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        try
        {
            await RunExtractDirectAsync(sevenZip, effectiveArchive, stagingDir, effectiveCodePage,
                selectedEntries, password, overwriteAll: true, progress, ct);

            await MergeStagedFilesAsync(stagingDir, destinationDir, onConflict, progress, ct);
            return destinationDir;
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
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
                await CompressTarGzAsync(sevenZip, listFile, options, progress, ct);
                return;
            }

            if (options.Format == ArchiveFormat.Tar)
            {
                var tarArgs = new List<string>
                {
                    "a", "-ttar", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-y",
                    options.OutputPath,
                    $"@{listFile}"
                };
                await RunSevenZipWithProgressAsync(sevenZip, tarArgs, progress, ct);
                return;
            }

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

            await RunSevenZipWithProgressAsync(sevenZip, args, progress, ct);
        }
        finally
        {
            try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
        }
    }

    private static async Task CompressTarGzAsync(
        string sevenZip,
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
            await RunSevenZipWithProgressAsync(sevenZip, tarArgs, stage1Progress, ct);

            if (File.Exists(options.OutputPath))
                File.Delete(options.OutputPath);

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
        IProgress<ProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);
        var listFile = Path.Combine(Path.GetTempPath(), $"fzip_add_{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(listFile, sourcePaths, new UTF8Encoding(false), ct);
            var args = new List<string> { "a", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-y" };
            if (IsZipLike(archivePath)) args.Add("-mcu=on");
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

    public async Task DeleteEntriesAsync(
        string archivePath,
        IReadOnlyList<string> entryPaths,
        string? password = null,
        IProgress<ProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        var sevenZip = SevenZipLocator.EnsureSevenZipExe(_customSevenZipPath);
        var listFile = Path.Combine(Path.GetTempPath(), $"fzip_del_{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllLinesAsync(listFile, entryPaths, new UTF8Encoding(false), ct);
            var args = new List<string> { "d", "-sccUTF-8", "-scsUTF-8", "-bsp1", "-y" };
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

    private static async Task RunSevenZipWithProgressAsync(
        string sevenZip,
        IReadOnlyList<string> args,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        using var proc = CreateSevenZipProcess(sevenZip, args);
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

    private static Process CreateSevenZipProcess(string sevenZip, IReadOnlyList<string> args)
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

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    [GeneratedRegex(@"(\.tar\.(gz|bz2|xz|zst)|\.part\d+\.rar|\.(7z|zip)\.\d{3}|\.[A-Za-z0-9]{1,5})$", RegexOptions.IgnoreCase)]
    private static partial Regex MultiPartSuffixRegex();
}
