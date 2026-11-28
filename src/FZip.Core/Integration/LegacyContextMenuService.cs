using Microsoft.Win32;

namespace FZip.Core.Integration;

/// <summary>
/// Registers classic Windows Explorer context menus under HKCU\Software\Classes (zero UAC required).
/// Works on Windows 10, Windows 11 Shift+F10 / Classic Menu, and acts as an always-available fallback on locked corporate PCs.
/// </summary>
public static class LegacyContextMenuService
{
    private const string MenuKeyName = "FZipMenu";
    private const string CommandStoreBase = @"Software\Classes\FZip.Commands\shell";

    public static void Register(string exePath, bool korean = true)
    {
        var fullExe = Path.GetFullPath(exePath);

        // 1. Archive files: cascading menu with Smart Extract / Extract Here / Extract to Subfolder / Compress
        RegisterArchiveMenu(@"Software\Classes\*\shell\" + MenuKeyName, fullExe, korean, isFolder: false);
        // 2. Folders: Compress with FZip
        RegisterFolderMenu(@"Software\Classes\Directory\shell\" + MenuKeyName, fullExe, korean);

        FileAssociationService.NotifyShellAssocChanged();
    }

    public static void Unregister()
    {
        TryDelete(@"Software\Classes\*\shell\" + MenuKeyName);
        TryDelete(@"Software\Classes\Directory\shell\" + MenuKeyName);
        TryDelete(CommandStoreBase);
        FileAssociationService.NotifyShellAssocChanged();
    }

    public static bool IsRegistered()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\*\shell\" + MenuKeyName);
        return k != null;
    }

    private static void RegisterArchiveMenu(string rootPath, string exePath, bool ko, bool isFolder)
    {
        using var root = Registry.CurrentUser.CreateSubKey(rootPath);
        root.SetValue("MUIVerb", "FZip");
        root.SetValue("Icon", $"\"{exePath}\",0");
        root.SetValue("SubCommands", string.Empty);

        using var shell = root.CreateSubKey("shell");

        CreateVerb(shell, "01_SmartExtract",
            ko ? "알아서 풀기" : "Extract Smart",
            exePath, $"\"{exePath}\" --smart-extract \"%1\"");

        CreateVerb(shell, "02_ExtractHere",
            ko ? "여기에 풀기" : "Extract Here",
            exePath, $"\"{exePath}\" --extract-here \"%1\"");

        CreateVerb(shell, "03_ExtractSubfolder",
            ko ? "하위 폴더에 풀기" : "Extract to Subfolder",
            exePath, $"\"{exePath}\" --extract-folder \"%1\"");

        CreateVerb(shell, "04_Compress",
            ko ? "FZip으로 압축..." : "Compress with FZip...",
            exePath, $"\"{exePath}\" --compress \"%1\"");
    }

    private static void RegisterFolderMenu(string rootPath, string exePath, bool ko)
    {
        using var root = Registry.CurrentUser.CreateSubKey(rootPath);
        root.SetValue("MUIVerb", ko ? "FZip으로 압축..." : "Compress with FZip...");
        root.SetValue("Icon", $"\"{exePath}\",0");

        using var cmd = root.CreateSubKey("command");
        cmd.SetValue(null, $"\"{exePath}\" --compress \"%1\"");
    }

    private static void CreateVerb(RegistryKey shellKey, string keyName, string label, string exePath, string command)
    {
        using var verb = shellKey.CreateSubKey(keyName);
        verb.SetValue("MUIVerb", label);
        verb.SetValue("Icon", $"\"{exePath}\",0");
        using var cmd = verb.CreateSubKey("command");
        cmd.SetValue(null, command);
    }

    private static void TryDelete(string path)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false); } catch { }
    }
}
