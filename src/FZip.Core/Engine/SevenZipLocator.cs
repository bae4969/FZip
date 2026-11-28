using System.Reflection;

namespace FZip.Core.Engine;

/// <summary>
/// Locates or extracts external 7-Zip binaries (7z.exe + 7z.dll) to %LocalAppData%\FZip\engine\.
/// Keeping 7-Zip as separate, replaceable external executables satisfies LGPL v2.1 compliance.
/// </summary>
public static class SevenZipLocator
{
    private const string EngineVersion = "26.06";

    public static string EngineDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FZip", "engine", EngineVersion);

    public static string EnsureSevenZipExe(string? customOverridePath = null)
    {
        // 1. User-configured LGPL replacement path
        if (!string.IsNullOrWhiteSpace(customOverridePath) && File.Exists(customOverridePath))
            return customOverridePath;

        // 2. Check already extracted engine directory (user may also replace files here)
        var targetDir = EngineDirectory;
        var targetExe = Path.Combine(targetDir, "7z.exe");
        var targetDll = Path.Combine(targetDir, "7z.dll");
        if (File.Exists(targetExe) && File.Exists(targetDll))
            return targetExe;

        // 3. Extract from embedded resources (single-file portable exe mode)
        var entryAsm = Assembly.GetEntryAssembly();
        if (entryAsm != null && TryExtractEmbeddedEngine(entryAsm, targetDir))
            return targetExe;

        // 4. Development / test workspace fallback: walk upward looking for assets/7zip/7z.exe
        var probe = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(probe); i++)
        {
            var candidate = Path.Combine(probe, "assets", "7zip", "7z.exe");
            if (File.Exists(candidate))
                return candidate;
            var direct = Path.Combine(probe, "7z.exe");
            if (File.Exists(direct))
                return direct;
            probe = Path.GetDirectoryName(probe);
        }

        // 5. System-installed 7-Zip fallback
        var progFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        if (File.Exists(progFiles))
            return progFiles;

        throw new FileNotFoundException("7z.exe engine could not be found or extracted.");
    }

    public static string ReadThirdPartyLicenseText()
    {
        var entryAsm = Assembly.GetEntryAssembly();
        if (entryAsm != null)
        {
            using var s = entryAsm.GetManifestResourceStream("FZip.Resources.THIRD-PARTY-LICENSES.md");
            if (s != null)
            {
                using var reader = new StreamReader(s);
                return reader.ReadToEnd();
            }
        }

        var probe = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(probe); i++)
        {
            var candidate = Path.Combine(probe, "THIRD-PARTY-LICENSES.md");
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            probe = Path.GetDirectoryName(probe);
        }

        return "FZip (MIT License) uses 7-Zip (GNU LGPL v2.1 + unRAR restriction) as an external replaceable process.";
    }

    private static bool TryExtractEmbeddedEngine(Assembly asm, string targetDir)
    {
        using var exeStream = asm.GetManifestResourceStream("FZip.Resources.7z.exe");
        using var dllStream = asm.GetManifestResourceStream("FZip.Resources.7z.dll");
        if (exeStream == null || dllStream == null)
            return false;

        Directory.CreateDirectory(targetDir);
        WriteAtomic(exeStream, Path.Combine(targetDir, "7z.exe"));
        WriteAtomic(dllStream, Path.Combine(targetDir, "7z.dll"));

        using var licStream = asm.GetManifestResourceStream("FZip.Resources.7z-License.txt");
        if (licStream != null)
            WriteAtomic(licStream, Path.Combine(targetDir, "License.txt"));

        return true;
    }

    private static void WriteAtomic(Stream src, string destPath)
    {
        var tmp = destPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                src.CopyTo(fs);
            }
            File.Move(tmp, destPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
            if (!File.Exists(destPath))
                throw;
        }
    }
}
