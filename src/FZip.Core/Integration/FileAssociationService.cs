using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FZip.Core.Integration;

public sealed record ExtensionAssociationStatus(
    string Extension,
    bool IsRegisteredByFZip,
    bool IsEffectiveDefaultFZip,
    bool IsLockedByOtherApp,
    string? EffectiveProgId);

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

    public static string NormalizeExtension(string ext)
    {
        var trimmed = ext.Trim().ToLowerInvariant();
        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }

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

    public static ExtensionAssociationStatus EvaluateExtensionStatus(
        string ext,
        bool isRegisteredByFZip,
        string? userChoiceLatestProgId,
        string? userChoiceProgId,
        string? hkcuClassDefaultProgId)
    {
        var normalized = NormalizeExtension(ext);
        var userChoice = !string.IsNullOrWhiteSpace(userChoiceLatestProgId)
            ? userChoiceLatestProgId.Trim()
            : (!string.IsNullOrWhiteSpace(userChoiceProgId) ? userChoiceProgId.Trim() : null);

        if (userChoice != null)
        {
            bool isFZip = userChoice.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase);
            return new ExtensionAssociationStatus(
                normalized,
                isRegisteredByFZip,
                IsEffectiveDefaultFZip: isFZip,
                IsLockedByOtherApp: !isFZip,
                EffectiveProgId: userChoice);
        }

        var hkcuProgId = string.IsNullOrWhiteSpace(hkcuClassDefaultProgId) ? null : hkcuClassDefaultProgId.Trim();
        bool isHkcuFZip = hkcuProgId != null && hkcuProgId.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase);
        return new ExtensionAssociationStatus(
            normalized,
            isRegisteredByFZip,
            IsEffectiveDefaultFZip: isHkcuFZip,
            IsLockedByOtherApp: false,
            EffectiveProgId: hkcuProgId);
    }

    public static string FormatProgIdDisplayName(string? progId, bool korean)
    {
        if (string.IsNullOrWhiteSpace(progId))
            return korean ? "미연결" : "Unassigned";

        var p = progId.Trim();
        if (p.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase))
            return "FZip";
        if (p.Equals("CompressedFolder", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("Windows.IsoFile", StringComparison.OrdinalIgnoreCase))
            return korean ? "Windows 탐색기" : "Windows Explorer";
        if (p.StartsWith("Bandizip", StringComparison.OrdinalIgnoreCase))
            return "Bandizip";
        if (p.StartsWith("7-Zip", StringComparison.OrdinalIgnoreCase))
            return "7-Zip";
        if (p.StartsWith("WinRAR", StringComparison.OrdinalIgnoreCase))
            return "WinRAR";
        if (p.StartsWith("ALZip", StringComparison.OrdinalIgnoreCase))
            return "ALZip";
        if (p.StartsWith("NanaZip", StringComparison.OrdinalIgnoreCase))
            return "NanaZip";

        var dot = p.IndexOf('.');
        return dot > 0 ? p[..dot] : p;
    }

    public static IReadOnlyList<ExtensionAssociationStatus> GetExtensionStatuses(IEnumerable<string>? extensions = null)
    {
        var registeredSet = GetRegisteredExtensions();
        var list = new List<ExtensionAssociationStatus>();

        foreach (var rawExt in extensions ?? DefaultExtensions)
        {
            var ext = NormalizeExtension(rawExt);
            var progId = GetProgIdForExtension(ext);
            bool isReg = registeredSet.Contains(ext);
            if (!isReg)
            {
                using var progKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{progId}");
                isReg = progKey != null;
            }

            string? ucl = ReadUserChoiceLatestProgId(ext);
            string? uc = ReadUserChoiceProgId(ext);
            string? hkcuCls = ReadHkcuClassDefaultProgId(ext);

            list.Add(EvaluateExtensionStatus(ext, isReg, ucl, uc, hkcuCls));
        }

        return list;
    }

    public static HashSet<string> GetRegisteredExtensions()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var assocKey = Registry.CurrentUser.OpenSubKey(@"Software\FZip\Capabilities\FileAssociations");
            if (assocKey != null)
            {
                foreach (var name in assocKey.GetValueNames())
                {
                    if (!string.IsNullOrWhiteSpace(name))
                        result.Add(NormalizeExtension(name));
                }
            }
        }
        catch { }

        if (result.Count == 0)
        {
            foreach (var ext in DefaultExtensions)
            {
                using var progKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{GetProgIdForExtension(ext)}");
                if (progKey != null)
                    result.Add(ext);
            }
        }

        return result;
    }

    public static void RegisterAll(string exePath) => Register(exePath, DefaultExtensions);

    public static void ApplySelection(string exePath, IEnumerable<string> selectedExtensions)
    {
        var selected = selectedExtensions
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(NormalizeExtension)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (selected.Count == 0)
        {
            Unregister();
            return;
        }

        var selectedSet = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);

        // Remove unselected default extensions before registering the chosen set
        foreach (var ext in DefaultExtensions)
        {
            if (!selectedSet.Contains(ext))
                UnregisterSingleExtension(ext);
        }

        Register(exePath, selected);
    }

    public static void Register(string exePath, IEnumerable<string>? extensions = null)
    {
        var exts = (extensions ?? DefaultExtensions)
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(NormalizeExtension)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (exts.Count == 0)
        {
            Unregister();
            return;
        }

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

        // Prune stale FileAssociations entries not in the requested set
        var extSet = new HashSet<string>(exts, StringComparer.OrdinalIgnoreCase);
        foreach (var existingName in assocKey.GetValueNames())
        {
            if (!extSet.Contains(NormalizeExtension(existingName)))
                assocKey.DeleteValue(existingName, throwOnMissingValue: false);
        }

        // Clean legacy single ProgID if upgrading from earlier registration
        TryDeleteSubKeyTree($@"Software\Classes\{ProgIdPrefix}");

        foreach (var ext in exts)
        {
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
            UnregisterSingleExtension(ext);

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

    private static void UnregisterSingleExtension(string ext)
    {
        var normalized = NormalizeExtension(ext);
        var progId = GetProgIdForExtension(normalized);
        try
        {
            using var extKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{normalized}", writable: true);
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

        try
        {
            using var assocKey = Registry.CurrentUser.OpenSubKey(@"Software\FZip\Capabilities\FileAssociations", writable: true);
            assocKey?.DeleteValue(normalized, throwOnMissingValue: false);
        }
        catch { }

        TryDeleteSubKeyTree($@"Software\Classes\{progId}");
    }

    public static bool IsRegistered()
    {
        if (GetRegisteredExtensions().Count > 0) return true;
        using var legacy = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgIdPrefix}");
        return legacy != null;
    }

    public static void SyncIfRegistered(string exePath)
    {
        try
        {
            if (!IsRegistered()) return;
            var registered = GetRegisteredExtensions();
            Register(exePath, registered.Count > 0 ? registered : DefaultExtensions);
        }
        catch { /* Best-effort background sync */ }
    }

    private static string? ReadUserChoiceLatestProgId(string ext)
    {
        try
        {
            using var subKey = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoiceLatest\ProgId");
            if (subKey?.GetValue("ProgId") is string s && !string.IsNullOrWhiteSpace(s))
                return s;

            using var parentKey = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoiceLatest");
            if (parentKey?.GetValue("ProgId") is string ps && !string.IsNullOrWhiteSpace(ps))
                return ps;
        }
        catch { }
        return null;
    }

    private static string? ReadUserChoiceProgId(string ext)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice");
            if (key?.GetValue("ProgId") is string s && !string.IsNullOrWhiteSpace(s))
                return s;
        }
        catch { }
        return null;
    }

    private static string? ReadHkcuClassDefaultProgId(string ext)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}");
            if (key?.GetValue(null) is string s && !string.IsNullOrWhiteSpace(s))
                return s;
        }
        catch { }
        return null;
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
