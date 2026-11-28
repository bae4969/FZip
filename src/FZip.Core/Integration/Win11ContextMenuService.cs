using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace FZip.Core.Integration;

public sealed record Win11RegistrationResult(bool Success, string Message, bool UsedDeveloperMode);

/// <summary>
/// Manages Windows 11 Modern Context Menu registration via Sparse MSIX + native COM IExplorerCommand (FZipShell.dll).
/// Keeps FZip distributed as a single exe: extracts shell files to %LocalAppData%\FZip\shell\ on demand and removes them cleanly on unregister.
/// </summary>
public static class Win11ContextMenuService
{
    public const string PackageName = "FZip.ShellExtension";

    public static string ShellDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FZip", "shell");

    public static bool HasEmbeddedOrLocalShellAssets()
    {
        var asm = Assembly.GetEntryAssembly();
        if (asm?.GetManifestResourceStream("FZip.Resources.FZipShell.dll") != null)
            return true;

        return FindDevShellAsset("FZipShell.dll") != null;
    }

    public static async Task<bool> IsRegisteredAsync()
    {
        var (code, stdout, _) = await RunPowerShellAsync(
            $"if (Get-AppxPackage -Name '{PackageName}' -ErrorAction SilentlyContinue) {{ 'INSTALLED' }} else {{ 'NONE' }}");
        return code == 0 && stdout.Contains("INSTALLED", StringComparison.OrdinalIgnoreCase);
    }

    public static async Task SyncInstalledShellIfNeededAsync(string fzipExePath, bool korean = true)
    {
        try
        {
            if (!await IsRegisteredAsync())
                return;

            var fullExe = Path.GetFullPath(fzipExePath);
            using (var cfg = Registry.CurrentUser.CreateSubKey(@"Software\FZip"))
            {
                cfg.SetValue("ExePath", fullExe);
                cfg.SetValue("Language", korean ? "ko" : "en");
            }

            var shellDir = ShellDirectory;
            Directory.CreateDirectory(shellDir);
            var dllPath = Path.Combine(shellDir, "FZipShell.dll");

            if (!IsAssetUpToDate("FZipShell.dll", dllPath))
                ExtractAsset("FZipShell.dll", dllPath);
        }
        catch { /* Best-effort background sync */ }
    }

    public static async Task<Win11RegistrationResult> RegisterAsync(string fzipExePath, bool korean = true, bool forceReinstall = false)
    {
        var fullExe = Path.GetFullPath(fzipExePath);
        var shellDir = ShellDirectory;
        Directory.CreateDirectory(shellDir);

        // Save current FZip.exe path & language in HKCU so FZipShell.dll always invokes the right portable exe!
        using (var cfg = Registry.CurrentUser.CreateSubKey(@"Software\FZip"))
        {
            cfg.SetValue("ExePath", fullExe);
            cfg.SetValue("Language", korean ? "ko" : "en");
        }

        // If Sparse MSIX is already registered, only update the external FZipShell.dll —
        // no need to remove/reinstall MSIX or re-trust certificates!
        if (!forceReinstall && await IsRegisteredAsync())
        {
            var dllPath = Path.Combine(shellDir, "FZipShell.dll");
            if (!IsAssetUpToDate("FZipShell.dll", dllPath))
                ExtractAsset("FZipShell.dll", dllPath);

            return new Win11RegistrationResult(true,
                korean
                    ? "Windows 11 신형 우클릭 메뉴가 최신 DLL로 동기화되었습니다."
                    : "Windows 11 modern context menu synced to the latest shell DLL.",
                false);
        }

        // Extract FZipShell.dll, FZipShell.msix, FZipShell.cer, AppxManifest.xml
        bool extractedDll = ExtractAsset("FZipShell.dll", Path.Combine(shellDir, "FZipShell.dll"));
        bool extractedMsix = ExtractAsset("FZipShell.msix", Path.Combine(shellDir, "FZipShell.msix"));
        bool extractedCer = ExtractAsset("FZipShell.cer", Path.Combine(shellDir, "FZipShell.cer"));
        bool extractedManifest = ExtractAsset("AppxManifest.xml", Path.Combine(shellDir, "AppxManifest.xml"));

        if (!extractedDll)
            return new Win11RegistrationResult(false, "FZipShell.dll asset not found.", false);

        // Remove any previous registration first
        await RunPowerShellAsync($"Get-AppxPackage -Name '{PackageName}' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue");

        var msixPath = Path.Combine(shellDir, "FZipShell.msix");
        var cerPath = Path.Combine(shellDir, "FZipShell.cer");
        var manifestPath = Path.Combine(shellDir, "AppxManifest.xml");

        // 1. Try Signed Sparse MSIX (works on normal Win11 PCs if cert is trusted)
        if (extractedMsix && File.Exists(msixPath))
        {
            // Ensure cert is trusted in CurrentUser\Root or LocalMachine\Root if possible
            if (extractedCer && File.Exists(cerPath))
            {
                await RunPowerShellAsync(
                    $"Import-Certificate -FilePath '{EscapePs(cerPath)}' -CertStoreLocation 'Cert:\\CurrentUser\\Root' -ErrorAction SilentlyContinue | Out-Null");
            }

            var (code, stdout, stderr) = await RunPowerShellAsync(
                $"Add-AppxPackage -Path '{EscapePs(msixPath)}' -ExternalLocation '{EscapePs(shellDir)}' -ErrorAction Stop");

            if (code == 0)
                return new Win11RegistrationResult(true, "Windows 11 신형 우클릭 메뉴(Sparse MSIX)가 등록되었습니다.", false);

            // 2. Fallback: Developer Mode unpacked registration (no cert required)
            if (extractedManifest && File.Exists(manifestPath))
            {
                var (devCode, _, devErr) = await RunPowerShellAsync(
                    $"Add-AppxPackage -Register '{EscapePs(manifestPath)}' -ExternalLocation '{EscapePs(shellDir)}' -ErrorAction Stop");

                if (devCode == 0)
                    return new Win11RegistrationResult(true, "Windows 11 신형 우클릭 메뉴(개발자 모드)가 등록되었습니다.", true);

                var certHint = extractedCer
                    ? $"\n인증서 경로: {cerPath}\n(관리자 권한으로 '신뢰할 수 있는 루트 인증 기관'에 인증서를 설치하거나 Windows 개발자 모드를 켜면 신형 메뉴가 활성화됩니다.)"
                    : string.Empty;

                return new Win11RegistrationResult(false,
                    $"신형 메뉴 등록 실패 (구형 우클릭 메뉴는 정상 동작합니다).\n사유: {TrimError(stderr, devErr)}{certHint}", false);
            }

            return new Win11RegistrationResult(false, $"신형 메뉴 등록 실패: {TrimError(stderr, stdout)}", false);
        }

        // Unpacked only fallback
        if (extractedManifest && File.Exists(manifestPath))
        {
            var (devCode, _, devErr) = await RunPowerShellAsync(
                $"Add-AppxPackage -Register '{EscapePs(manifestPath)}' -ExternalLocation '{EscapePs(shellDir)}' -ErrorAction Stop");
            return devCode == 0
                ? new Win11RegistrationResult(true, "Windows 11 신형 우클릭 메뉴가 등록되었습니다.", true)
                : new Win11RegistrationResult(false, $"신형 메뉴 등록 실패: {devErr}", false);
        }

        return new Win11RegistrationResult(false, "Sparse MSIX 패키지가 없습니다.", false);
    }

    public static async Task<Win11RegistrationResult> UnregisterAsync()
    {
        var (code, _, stderr) = await RunPowerShellAsync(
            $"Get-AppxPackage -Name '{PackageName}' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue");

        try
        {
            if (Directory.Exists(ShellDirectory))
                Directory.Delete(ShellDirectory, recursive: true);
        }
        catch { /* Explorer may hold DLL briefly until restarted */ }

        return code == 0
            ? new Win11RegistrationResult(true, "Windows 11 신형 우클릭 메뉴가 해제되었습니다.", false)
            : new Win11RegistrationResult(false, stderr, false);
    }

    public static void InstallCertificateWithElevation()
    {
        var cerPath = Path.Combine(ShellDirectory, "FZipShell.cer");
        if (!File.Exists(cerPath))
        {
            Directory.CreateDirectory(ShellDirectory);
            ExtractAsset("FZipShell.cer", cerPath);
        }
        if (!File.Exists(cerPath)) return;

        // Opens standard Windows UAC prompt to trust FZipShell.cer in LocalMachine\Root
        Process.Start(new ProcessStartInfo
        {
            FileName = "certutil.exe",
            Arguments = $"-addstore -f Root \"{cerPath}\"",
            UseShellExecute = true,
            Verb = "runas"
        });
    }

    private static bool IsAssetUpToDate(string fileName, string destPath)
    {
        if (!File.Exists(destPath)) return false;

        byte[]? embeddedHash = null;
        var asm = Assembly.GetEntryAssembly();
        if (asm != null)
        {
            using var s = asm.GetManifestResourceStream($"FZip.Resources.{fileName}");
            if (s != null)
                embeddedHash = SHA256.HashData(s);
        }

        if (embeddedHash == null)
        {
            var devPath = FindDevShellAsset(fileName);
            if (devPath != null)
            {
                using var fs = File.OpenRead(devPath);
                embeddedHash = SHA256.HashData(fs);
            }
        }

        if (embeddedHash == null) return true;

        try
        {
            using var existing = File.OpenRead(destPath);
            var existingHash = SHA256.HashData(existing);
            return embeddedHash.SequenceEqual(existingHash);
        }
        catch
        {
            return false;
        }
    }

    private static bool ExtractAsset(string fileName, string destPath)
    {
        // Best-effort cleanup of previous .old files
        try
        {
            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                foreach (var old in Directory.GetFiles(dir, "*.old"))
                {
                    try { File.Delete(old); } catch { }
                }
            }
        }
        catch { }

        // If destination DLL is currently loaded in explorer.exe, rename it aside first (Windows permits renaming a loaded DLL)
        if (File.Exists(destPath))
        {
            try
            {
                File.Delete(destPath);
            }
            catch
            {
                try
                {
                    var backup = $"{destPath}.{Guid.NewGuid():N}.old";
                    File.Move(destPath, backup);
                }
                catch { }
            }
        }

        var asm = Assembly.GetEntryAssembly();
        if (asm != null)
        {
            using var s = asm.GetManifestResourceStream($"FZip.Resources.{fileName}");
            if (s != null)
            {
                using var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                s.CopyTo(fs);
                return true;
            }
        }

        var devPath = FindDevShellAsset(fileName);
        if (devPath != null)
        {
            File.Copy(devPath, destPath, overwrite: true);
            return true;
        }

        return false;
    }

    private static string? FindDevShellAsset(string fileName)
    {
        var probe = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(probe); i++)
        {
            var candidate = Path.Combine(probe, "assets", "shell", fileName);
            if (File.Exists(candidate))
                return candidate;
            probe = Path.GetDirectoryName(probe);
        }
        return null;
    }

    private static string EscapePs(string s) => s.Replace("'", "''");

    private static string TrimError(string a, string b)
    {
        var text = string.IsNullOrWhiteSpace(a) ? b : a;
        return text.Length > 320 ? text[..320] + "..." : text.Trim();
    }

    private static async Task<(int Code, string Stdout, string Stderr)> RunPowerShellAsync(string script)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        proc.StartInfo.ArgumentList.Add("-NoProfile");
        proc.StartInfo.ArgumentList.Add("-NonInteractive");
        proc.StartInfo.ArgumentList.Add("-ExecutionPolicy");
        proc.StartInfo.ArgumentList.Add("Bypass");
        proc.StartInfo.ArgumentList.Add("-Command");
        proc.StartInfo.ArgumentList.Add(script);
        proc.Start();

        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, await stdoutTask, await stderrTask);
    }
}
