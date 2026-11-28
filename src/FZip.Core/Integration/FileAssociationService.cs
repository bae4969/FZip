using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FZip.Core.Integration;

/// <summary>
/// Registers FZip file associations under HKCU\Software\Classes (no UAC required),
/// assigning distinct ProgIDs and extension-specific icons (.zip, .7z, .rar, .tar, .gz, etc.).
/// </summary>
public static class FileAssociationService
{
    public const string ProgIdPrefix = "FZip.Archive";
    public static readonly string[] DefaultExtensions =
    [
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".iso", ".cbz"
    ];

    public static string IconsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FZip", "icons");

    public static string GetProgIdForExtension(string ext)
    {
        var clean = ext.Trim().TrimStart('.').ToLowerInvariant();
        return $"{ProgIdPrefix}.{clean}";
    }

    public static string GetFriendlyTypeName(string ext)
    {
        var upper = ext.Trim().TrimStart('.').ToUpperInvariant();
        return $"FZip {upper} Archive";
    }

    public static void Register(string exePath, IEnumerable<string>? extensions = null)
    {
        var exts = (extensions ?? DefaultExtensions).ToList();
        var fullExe = Path.GetFullPath(exePath);

        // Extract embedded per-extension .ico files to %LocalAppData%\FZip\icons\
        ExtractAllExtensionIcons();

        // Register Application entry & Capabilities
        using (var appKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\FZip.exe\shell\open\command"))
            appKey.SetValue(null, $"\"{fullExe}\" \"%1\"");

        using var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        regApps.SetValue("FZip", @"Software\FZip\Capabilities");

        using var capKey = Registry.CurrentUser.CreateSubKey(@"Software\FZip\Capabilities");
        capKey.SetValue("ApplicationName", "FZip");
        capKey.SetValue("ApplicationDescription", "Clean portable archive manager");
        using var assocKey = capKey.CreateSubKey("FileAssociations");

        // Clean legacy single ProgID if upgrading from earlier registration
        TryDeleteSubKeyTree($@"Software\Classes\{ProgIdPrefix}");

        foreach (var rawExt in exts)
        {
            var ext = rawExt.StartsWith('.') ? rawExt.ToLowerInvariant() : "." + rawExt.ToLowerInvariant();
            var progId = GetProgIdForExtension(ext);
            var iconValue = ResolveIconValueForExtension(ext, fullExe);

            using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}"))
            {
                progKey.SetValue(null, GetFriendlyTypeName(ext));
                using var iconKey = progKey.CreateSubKey("DefaultIcon");
                iconKey.SetValue(null, iconValue);
                using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
                cmdKey.SetValue(null, $"\"{fullExe}\" \"%1\"");
            }

            assocKey.SetValue(ext, progId);

            using var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}");
            extKey.SetValue(null, progId);

            using var openWith = extKey.CreateSubKey("OpenWithProgids");
            openWith.DeleteValue(ProgIdPrefix, throwOnMissingValue: false);
            openWith.SetValue(progId, string.Empty, RegistryValueKind.String);
        }

        NotifyShellAssocChanged();
    }

    public static void Unregister()
    {
        foreach (var ext in DefaultExtensions)
        {
            var progId = GetProgIdForExtension(ext);
            try
            {
                using var extKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}", writable: true);
                if (extKey != null)
                {
                    var current = extKey.GetValue(null) as string;
                    if (!string.IsNullOrEmpty(current) &&
                        current.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        extKey.DeleteValue(string.Empty, throwOnMissingValue: false);
                    }

                    using var ow = extKey.OpenSubKey("OpenWithProgids", writable: true);
                    ow?.DeleteValue(ProgIdPrefix, throwOnMissingValue: false);
                    ow?.DeleteValue(progId, throwOnMissingValue: false);
                }
            }
            catch { }

            TryDeleteSubKeyTree($@"Software\Classes\{progId}");
        }

        TryDeleteSubKeyTree($@"Software\Classes\{ProgIdPrefix}");
        TryDeleteSubKeyTree(@"Software\Classes\Applications\FZip.exe");
        TryDeleteSubKeyTree(@"Software\FZip");

        try
        {
            using var regApps = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true);
            regApps?.DeleteValue("FZip", throwOnMissingValue: false);
        }
        catch { }

        try
        {
            if (Directory.Exists(IconsDirectory))
                Directory.Delete(IconsDirectory, recursive: true);
        }
        catch { }

        NotifyShellAssocChanged();
    }

    public static bool IsRegistered()
    {
        using var perExt = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{GetProgIdForExtension(".zip")}");
        if (perExt != null) return true;
        using var legacy = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgIdPrefix}");
        return legacy != null;
    }

    public static void SyncIfRegistered(string exePath)
    {
        try
        {
            if (IsRegistered())
                Register(exePath);
        }
        catch { /* Best-effort background sync */ }
    }

    public static void OpenWindowsDefaultAppsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=FZip") { UseShellExecute = true });
        }
        catch
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
    }

    private static string ResolveIconValueForExtension(string ext, string fallbackExePath)
    {
        var clean = ext.TrimStart('.').ToLowerInvariant();
        var icoPath = Path.Combine(IconsDirectory, $"{clean}.ico");
        return File.Exists(icoPath) ? $"\"{icoPath}\",0" : $"\"{fallbackExePath}\",0";
    }

    private static void ExtractAllExtensionIcons()
    {
        var dir = IconsDirectory;
        Directory.CreateDirectory(dir);
        var asm = Assembly.GetEntryAssembly();

        foreach (var rawExt in DefaultExtensions)
        {
            var clean = rawExt.TrimStart('.').ToLowerInvariant();
            var fileName = $"{clean}.ico";
            var dest = Path.Combine(dir, fileName);

            using var stream = asm?.GetManifestResourceStream($"FZip.Resources.Icons.{fileName}");
            if (stream != null)
            {
                using var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
                stream.CopyTo(fs);
                continue;
            }

            // Dev workspace fallback
            var devIco = FindDevExtensionIcon(fileName);
            if (devIco != null)
                File.Copy(devIco, dest, overwrite: true);
        }
    }

    private static string? FindDevExtensionIcon(string fileName)
    {
        var probe = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(probe); i++)
        {
            var candidate = Path.Combine(probe, "assets", "icons", "ext", fileName);
            if (File.Exists(candidate))
                return candidate;
            probe = Path.GetDirectoryName(probe);
        }
        return null;
    }

    private static void TryDeleteSubKeyTree(string subKey)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false); } catch { }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    public static void NotifyShellAssocChanged()
    {
        const uint SHCNE_ASSOCCHANGED = 0x08000000;
        const uint SHCNF_IDLIST = 0x0000;
        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
    }
}
