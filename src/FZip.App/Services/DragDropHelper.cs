using System.IO;
using System.Windows;
using System.Windows.Input;
using FZip.Core.Engine;
using FZip.Core.Models;

namespace FZip.App.Services;

public sealed record DragOutItem(string NormalizedPath, bool IsDirectory);

public static class DragDropHelper
{
    private const string DragTempRootName = "FZip_Drag";
    private static readonly List<string> PreviewTempFoldersToCleanup = [];

    public static void TrackPreviewTempFolder(string folder)
    {
        lock (PreviewTempFoldersToCleanup)
            PreviewTempFoldersToCleanup.Add(folder);
    }

    public static void CleanupPreviewTempFolders()
    {
        lock (PreviewTempFoldersToCleanup)
        {
            foreach (var dir in PreviewTempFoldersToCleanup)
                TryDeleteDirectory(dir);
            PreviewTempFoldersToCleanup.Clear();
        }
    }

    /// <summary>
    /// Cleans up old drag-out staging folders left from previous sessions so Windows Explorer's
    /// asynchronous copy and "Replace or Skip Files" dialogs are never interrupted when FZip closes.
    /// </summary>
    public static void CleanupStaleDragTempFolders(TimeSpan? maxAge = null)
    {
        var cutoff = DateTime.UtcNow - (maxAge ?? TimeSpan.FromHours(1));
        var root = Path.Combine(Path.GetTempPath(), DragTempRootName);
        if (!Directory.Exists(root))
            return;

        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                try
                {
                    var lastWrite = Directory.GetLastWriteTimeUtc(dir);
                    if (lastWrite < cutoff)
                        TryDeleteDirectory(dir);
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Initiates an immediate OLE FileDrop drag using lightweight placeholders and performs the actual
    /// archive extraction inside <see cref="DragDrop.QueryContinueDragEvent"/> right before DRAGDROP_S_DROP.
    /// This eliminates mouse-up race conditions, avoids redundant archive listing, and prevents extracting
    /// when a drag is cancelled or dropped onto an invalid target.
    /// </summary>
    public static DragDropEffects StartDragOut(
        UIElement dragSource,
        ArchiveService service,
        ArchiveInfo archiveInfo,
        IReadOnlyList<DragOutItem> items,
        string? password)
    {
        if (items.Count == 0)
            return DragDropEffects.None;

        var tempDir = Path.Combine(Path.GetTempPath(), DragTempRootName, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(tempDir);
        var tempDirFull = Path.GetFullPath(tempDir);
        if (!tempDirFull.EndsWith(Path.DirectorySeparatorChar))
            tempDirFull += Path.DirectorySeparatorChar;

        var dropPaths = new List<string>();
        var placeholderFiles = new List<string>();
        var selectedPaths = new List<string>();

        try
        {
            foreach (var item in items)
            {
                var norm = ArchiveService.NormalizeEntryPath(item.NormalizedPath).Trim('/');
                if (string.IsNullOrEmpty(norm))
                    continue;

                var osRel = norm.Replace('/', Path.DirectorySeparatorChar);
                var full = Path.GetFullPath(Path.Combine(tempDir, osRel));
                if (!full.StartsWith(tempDirFull, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (item.IsDirectory)
                {
                    Directory.CreateDirectory(full);
                }
                else
                {
                    var parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    using (File.Create(full)) { }
                    placeholderFiles.Add(full);
                }

                dropPaths.Add(full);
                selectedPaths.Add(norm);
            }

            if (dropPaths.Count == 0)
            {
                TryDeleteDirectory(tempDir);
                return DragDropEffects.None;
            }
        }
        catch
        {
            TryDeleteDirectory(tempDir);
            throw;
        }

        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, dropPaths.ToArray());
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Copy)));

        DragDropEffects lastFeedbackEffects = DragDropEffects.None;
        bool extractionAttempted = false;
        bool extractionSucceeded = false;
        Exception? extractionError = null;

        GiveFeedbackEventHandler onGiveFeedback = (_, e) =>
        {
            lastFeedbackEffects = e.Effects;
        };

        QueryContinueDragEventHandler onQueryContinue = (_, e) =>
        {
            if (e.EscapePressed)
            {
                e.Action = DragAction.Cancel;
                e.Handled = true;
                return;
            }

            bool leftButtonDown = (e.KeyStates & DragDropKeyStates.LeftMouseButton) != 0;
            if (leftButtonDown)
            {
                e.Action = DragAction.Continue;
                e.Handled = true;
                return;
            }

            if (lastFeedbackEffects == DragDropEffects.None)
            {
                e.Action = DragAction.Cancel;
                e.Handled = true;
                return;
            }

            if (!extractionAttempted)
            {
                extractionAttempted = true;
                var prevCursor = Mouse.OverrideCursor;
                try
                {
                    Mouse.OverrideCursor = Cursors.Wait;

                    foreach (var placeholder in placeholderFiles)
                    {
                        if (File.Exists(placeholder))
                            File.Delete(placeholder);
                    }

                    service.ExtractEntriesDirect(archiveInfo, tempDir, selectedPaths, password);
                    extractionSucceeded = dropPaths.Any(p => File.Exists(p) || Directory.Exists(p));
                }
                catch (Exception ex)
                {
                    extractionError = ex;
                    extractionSucceeded = false;
                }
                finally
                {
                    Mouse.OverrideCursor = prevCursor;
                }
            }

            e.Action = extractionSucceeded ? DragAction.Drop : DragAction.Cancel;
            e.Handled = true;
        };

        DragDrop.AddGiveFeedbackHandler(dragSource, onGiveFeedback);
        DragDrop.AddQueryContinueDragHandler(dragSource, onQueryContinue);
        DragDropEffects result;
        try
        {
            result = DragDrop.DoDragDrop(dragSource, data, DragDropEffects.Copy);
        }
        finally
        {
            DragDrop.RemoveGiveFeedbackHandler(dragSource, onGiveFeedback);
            DragDrop.RemoveQueryContinueDragHandler(dragSource, onQueryContinue);
        }

        if (!extractionSucceeded)
        {
            TryDeleteDirectory(tempDir);
        }

        if (extractionError != null)
            throw extractionError;

        return result;
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                ArchiveService.ClearReadOnlyAttributesInDirectory(dir);
                Directory.Delete(dir, recursive: true);
            }
        }
        catch { /* File may still be open in external viewer or Explorer */ }
    }
}
