using System.IO;
using System.Windows;
using FZip.Core.Engine;
using FZip.Core.Models;

namespace FZip.App.Services;

public static class DragDropHelper
{
    private static readonly List<string> TempFoldersToCleanup = [];

    public static void TrackTempFolder(string folder)
    {
        lock (TempFoldersToCleanup)
            TempFoldersToCleanup.Add(folder);
    }

    public static void CleanupAllTempFolders()
    {
        lock (TempFoldersToCleanup)
        {
            foreach (var dir in TempFoldersToCleanup)
            {
                try
                {
                    if (Directory.Exists(dir))
                        Directory.Delete(dir, recursive: true);
                }
                catch { /* File may still be open in external viewer */ }
            }
            TempFoldersToCleanup.Clear();
        }
    }

    /// <summary>
    /// Extracts the dragged archive entries into a temporary staging folder and initiates an OLE FileDrop drag
    /// so Windows Explorer (and any Windows app) receives the real extracted files/folders at the drop target.
    /// </summary>
    public static async Task StartDragOutAsync(
        DependencyObject dragSource,
        ArchiveService service,
        string archivePath,
        IReadOnlyList<string> entryPaths,
        string? password,
        int? codePage)
    {
        if (entryPaths.Count == 0) return;

        var tempDir = Path.Combine(Path.GetTempPath(), "FZip_Drag", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        TrackTempFolder(tempDir);

        await service.ExtractAsync(
            archivePath,
            ExtractMode.CustomDirectory,
            customDestination: tempDir,
            selectedEntries: entryPaths,
            password: password,
            codePageOverride: codePage);

        // Locate the top-level extracted paths matching what the user selected
        var dropPaths = new List<string>();
        foreach (var raw in entryPaths)
        {
            var rel = raw.TrimEnd('/', '\\').Replace('/', Path.DirectorySeparatorChar);
            var full = Path.Combine(tempDir, rel);
            if (File.Exists(full) || Directory.Exists(full))
                dropPaths.Add(full);
        }

        if (dropPaths.Count == 0)
        {
            dropPaths.AddRange(Directory.GetFileSystemEntries(tempDir));
        }

        if (dropPaths.Count == 0) return;

        var data = new DataObject(DataFormats.FileDrop, dropPaths.ToArray());
        DragDrop.DoDragDrop(dragSource, data, DragDropEffects.Copy);
    }
}
