using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FZip.Core.Integration;

/// <summary>
/// Registers FZip file associations under HKCU\Software\Classes (no UAC required).
/// </summary>
public static class FileAssociationService
{
    public const string ProgIdPrefix = "FZip.Archive";
    public static readonly string[] DefaultExtensions =
    [
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".iso", ".cbz"
    ];

    public static void Register(string exePath, IEnumerable<string>? extensions = null)
    {
        var exts = (extensions ?? DefaultExtensions).ToList();
        var fullExe = Path.GetFullPath(exePath);

        // Register Application entry & Capabilities
        using (var appKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\FZip.exe\shell\open\command"))
            appKey.SetValue(null, $"\"{fullExe}\" \"%1\"");

        using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgIdPrefix}"))
        {
            progKey.SetValue(null, "FZip Archive");
            using var iconKey = progKey.CreateSubKey("DefaultIcon");
            iconKey.SetValue(null, $"\"{fullExe}\",0");
            using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
            cmdKey.SetValue(null, $"\"{fullExe}\" \"%1\"");
        }

        using var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        regApps.SetValue("FZip", @"Software\FZip\Capabilities");

        using var capKey = Registry.CurrentUser.CreateSubKey(@"Software\FZip\Capabilities");
        capKey.SetValue("ApplicationName", "FZip");
        capKey.SetValue("ApplicationDescription", "Clean portable archive manager");
        using var assocKey = capKey.CreateSubKey("FileAssociations");

        foreach (var rawExt in exts)
        {
            var ext = rawExt.StartsWith('.') ? rawExt.ToLowerInvariant() : "." + rawExt.ToLowerInvariant();
            assocKey.SetValue(ext, ProgIdPrefix);

            using var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}");
            // Only overwrite default if empty or already FZip
            var current = extKey.GetValue(null) as string;
            if (string.IsNullOrEmpty(current) || current.StartsWith(ProgIdPrefix, StringComparison.OrdinalIgnoreCase))
                extKey.SetValue(null, ProgIdPrefix);

            using var openWith = extKey.CreateSubKey("OpenWithProgids");
            openWith.SetValue(ProgIdPrefix, string.Empty, RegistryValueKind.String);
        }

        NotifyShellAssocChanged();
    }

    public static void Unregister()
    {
        foreach (var ext in DefaultExtensions)
        {
            try
            {
                using var extKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}", writable: true);
                if (extKey != null)
                {
                    if ((extKey.GetValue(null) as string)?.Equals(ProgIdPrefix, StringComparison.OrdinalIgnoreCase) == true)
                        extKey.DeleteValue(string.Empty, throwOnMissingValue: false);

                    using var ow = extKey.OpenSubKey("OpenWithProgids", writable: true);
                    ow?.DeleteValue(ProgIdPrefix, throwOnMissingValue: false);
                }
            }
            catch { }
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

        NotifyShellAssocChanged();
    }

    public static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgIdPrefix}");
        return key != null;
    }

    public static void OpenWindowsDefaultAppsSettings()
    {
        Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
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
