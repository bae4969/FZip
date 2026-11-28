using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FZip.Core.Update;

public sealed record UpdateCheckResult(
    Version CurrentVersion,
    string LatestTag,
    Version LatestVersion,
    bool IsUpdateAvailable,
    string ReleasePageUrl,
    string? ExeDownloadUrl,
    string? ChecksumDownloadUrl,
    string? ExpectedSha256 = null,
    string? CurrentExeSha256 = null);

/// <summary>
/// Strictly manual (user-initiated) update checker & SHA-256 verified self-updater via GitHub Releases.
/// Never runs in the background or on startup.
/// Supports both SemVer tags (v1.0.7) and date+sha tags (v2026.11.29-a1b2c3d),
/// using SHA-256 binary comparison against SHA256SUMS.txt for exact same-day merge detection.
/// </summary>
public static class UpdateService
{
    public const string RepoOwner = "bae4969";
    public const string RepoName = "FZip";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesWebUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetEntryAssembly()?.GetName().Version;
        if (v == null) return new Version(1, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"v{v.Major}.{v.Minor}.{v.Build}";
    }

    public static Version ParseSemVer(string tag)
    {
        var cleaned = tag.Trim().TrimStart('v', 'V');
        int dash = cleaned.IndexOf('-');
        if (dash >= 0) cleaned = cleaned[..dash];
        int plus = cleaned.IndexOf('+');
        if (plus >= 0) cleaned = cleaned[..plus];

        var parts = cleaned.Split('.');
        int major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        int patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;
        return new Version(major, minor, patch);
    }

    public static bool IsNewerVersion(Version current, Version latest)
    {
        var c = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        var l = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
        return l > c;
    }

    /// <summary>
    /// Determines whether an update is available, combining version comparison and SHA-256 hash comparison
    /// so same-day date-tagged releases (e.g. v2026.11.29-aaa vs v2026.11.29-bbb) are handled accurately.
    /// </summary>
    public static bool EvaluateUpdateAvailable(
        Version currentVersion,
        Version latestVersion,
        string? currentExeSha256,
        string? expectedReleaseSha256)
    {
        // Exact binary match with latest release -> always up-to-date
        if (!string.IsNullOrEmpty(currentExeSha256) &&
            !string.IsNullOrEmpty(expectedReleaseSha256) &&
            currentExeSha256.Equals(expectedReleaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsNewerVersion(currentVersion, latestVersion))
            return true;

        // Same numeric version (e.g., two PR merges on the same date) with a different release hash
        var c = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
        var l = new Version(latestVersion.Major, latestVersion.Minor, Math.Max(0, latestVersion.Build));
        if (c == l &&
            !string.IsNullOrEmpty(currentExeSha256) &&
            !string.IsNullOrEmpty(expectedReleaseSha256))
        {
            return true;
        }

        return false;
    }

    public static string? ParseSha256ForFile(string checksumText, string fileName)
    {
        foreach (var rawLine in checksumText.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                parts[0].Length == 64 &&
                parts[1].TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return null;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using var client = CreateHttpClient();
        using var resp = await client.GetAsync(LatestReleaseApiUrl, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;

        var tag = root.GetProperty("tag_name").GetString() ?? "v1.0.0";
        var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? ReleasesWebUrl : ReleasesWebUrl;

        string? exeUrl = null;
        string? checksumUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? string.Empty;
                var dl = asset.GetProperty("browser_download_url").GetString();
                if (name.Equals("FZip.exe", StringComparison.OrdinalIgnoreCase))
                    exeUrl = dl;
                else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    checksumUrl = dl;
            }
        }

        string? expectedSha256 = null;
        if (!string.IsNullOrWhiteSpace(checksumUrl))
        {
            try
            {
                var checksumText = await client.GetStringAsync(checksumUrl, ct);
                expectedSha256 = ParseSha256ForFile(checksumText, "FZip.exe");
            }
            catch { /* Best-effort checksum prefetch */ }
        }

        var currentExeSha256 = await TryComputeCurrentExeSha256Async(ct);
        var current = GetCurrentVersion();
        var latest = ParseSemVer(tag);
        bool updateAvailable = EvaluateUpdateAvailable(current, latest, currentExeSha256, expectedSha256);

        return new UpdateCheckResult(
            CurrentVersion: current,
            LatestTag: tag,
            LatestVersion: latest,
            IsUpdateAvailable: updateAvailable,
            ReleasePageUrl: htmlUrl,
            ExeDownloadUrl: exeUrl,
            ChecksumDownloadUrl: checksumUrl,
            ExpectedSha256: expectedSha256,
            CurrentExeSha256: currentExeSha256);
    }

    public static bool CanWriteBesideExecutable(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(exePath));
            if (string.IsNullOrEmpty(dir)) return false;
            var probe = Path.Combine(dir, $".fzip_upd_probe_{Guid.NewGuid():N}.tmp");
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<string> DownloadAndVerifyUpdateAsync(
        UpdateCheckResult release,
        string currentExePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ExeDownloadUrl))
            throw new InvalidOperationException("Release does not contain a FZip.exe download asset.");

        var fullExe = Path.GetFullPath(currentExePath);
        var dir = Path.GetDirectoryName(fullExe) ?? Environment.CurrentDirectory;
        var stagedPath = Path.Combine(dir, "FZip.exe.new");

        try
        {
            using var client = CreateHttpClient();
            using var resp = await client.GetAsync(release.ExeDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Min(95.0, (double)readTotal / totalBytes * 95.0));
                }
            }

            var expectedHash = release.ExpectedSha256;
            if (string.IsNullOrEmpty(expectedHash) && !string.IsNullOrWhiteSpace(release.ChecksumDownloadUrl))
            {
                var checksumText = await client.GetStringAsync(release.ChecksumDownloadUrl, ct);
                expectedHash = ParseSha256ForFile(checksumText, "FZip.exe");
            }

            if (!string.IsNullOrEmpty(expectedHash))
            {
                await using var fs = new FileStream(stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var actualBytes = await SHA256.HashDataAsync(fs, ct);
                var actualHash = Convert.ToHexString(actualBytes).ToLowerInvariant();
                if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"SHA-256 verification failed.\nExpected: {expectedHash}\nActual: {actualHash}");
            }

            progress?.Report(100.0);
            return stagedPath;
        }
        catch
        {
            try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
            throw;
        }
    }

    public static void LaunchSelfReplaceScript(string currentExePath, string stagedNewExePath)
    {
        var fullExe = Path.GetFullPath(currentExePath);
        var fullNew = Path.GetFullPath(stagedNewExePath);
        var pid = Environment.ProcessId;
        var scriptPath = Path.Combine(Path.GetTempPath(), $"fzip_update_{Guid.NewGuid():N}.cmd");

        var script = $"""
            @echo off
            chcp 65001 >nul
            :waitloop
            tasklist /FI "PID eq {pid}" 2>nul | find "{pid}" >nul
            if not errorlevel 1 (
                timeout /t 1 /nobreak >nul
                goto waitloop
            )
            move /Y "{fullNew}" "{fullExe}" >nul
            if exist "{fullExe}" start "" "{fullExe}"
            del "%~f0"
            """;

        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    private static async Task<string?> TryComputeCurrentExeSha256Async(CancellationToken ct)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath) ||
                !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            await using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var hash = await SHA256.HashDataAsync(fs, ct);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FZip", GetCurrentVersion().ToString(3)));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
