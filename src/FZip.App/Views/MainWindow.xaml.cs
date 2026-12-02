using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FZip.App.Services;
using FZip.Core.Config;
using FZip.Core.Engine;
using FZip.Core.Models;
using Microsoft.Win32;

namespace FZip.App.Views;

public sealed class ArchiveRowItem : ISortableArchiveRow
{
    public required string FullPath { get; init; }
    public required string DisplayName { get; init; }
    public string TypeLabel { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public bool IsParentLink { get; init; }
    public long Size { get; init; }
    public long PackedSize { get; init; }
    public DateTime? Modified { get; init; }
    public bool IsEncrypted { get; init; }
    public ImageSource? FileIcon { get; init; }

    public string IconGlyph => IsParentLink ? "↩" : IsDirectory ? "📁" : "📄";
    public Visibility IconImageVisibility => FileIcon != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IconGlyphVisibility => FileIcon == null ? Visibility.Visible : Visibility.Collapsed;
    public FontWeight NameWeight => IsDirectory ? FontWeights.Medium : FontWeights.Normal;
    public Visibility EncryptedVisibility => IsEncrypted ? Visibility.Visible : Visibility.Collapsed;
    public string SizeText => IsDirectory || IsParentLink ? "" : FormatHelper.FormatBytes(Size);
    public string PackedSizeText => IsDirectory || IsParentLink ? "" : FormatHelper.FormatBytes(PackedSize);
    public string ModifiedText => Modified?.ToString("yyyy-MM-dd HH:mm") ?? "";
}

public partial class MainWindow : Window
{
    private readonly ArchiveService _service;
    private ArchiveInfo? _currentArchive;
    private string? _currentPassword;
    private string _currentFolder = string.Empty;
    private ArchiveSortColumn _sortColumn = ArchiveSortColumn.Type;
    private bool _sortAscending = true;
    private Point _dragStartPoint;
    private bool _canStartDrag;
    private ArchiveRowItem? _pendingSingleSelectItem;
    private bool _isDraggingOut;

    public MainWindow(string? initialArchivePath = null)
    {
        InitializeComponent();
        ThemeManager.ApplyWindowTitleBar(this);
        _service = new ArchiveService(App.Settings.CustomSevenZipPath);
        _sortColumn = App.Settings.SortColumn;
        _sortAscending = App.Settings.SortAscending;
        UpdateSortHeaderIndicators();

        Closed += (_, _) => DragDropHelper.CleanupPreviewTempFolders();

        if (!string.IsNullOrWhiteSpace(initialArchivePath) && File.Exists(initialArchivePath))
        {
            Loaded += async (_, _) => await OpenArchiveAsync(initialArchivePath);
        }
    }

    private async Task OpenArchiveAsync(string archivePath, string? password = null, string? preserveFolder = null)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var info = await _service.ListArchiveAsync(archivePath, password, App.Settings.DefaultZipCodePage);
            _currentArchive = info;
            _currentPassword = password;
            _currentFolder = ResolveValidFolder(info.Entries, preserveFolder);
            SearchBox.Text = string.Empty;

            Title = $"{Path.GetFileName(archivePath)} — FZip";
            EncodingBadgeText.Text = info.EncodingDisplayName;
            EncodingBadge.Visibility = Visibility.Visible;
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            FileListView.Visibility = Visibility.Visible;

            bool canModify = archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                          || archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);

            BtnSmartExtract.IsEnabled = true;
            BtnExtractTo.IsEnabled = true;
            BtnAddFiles.IsEnabled = canModify;

            RefreshFileList();
        }
        catch (ArchivePasswordRequiredException)
        {
            Mouse.OverrideCursor = null;
            var dlg = new PasswordDialog { Owner = this };
            if (dlg.ShowDialog() == true)
                await OpenArchiveAsync(archivePath, dlg.EnteredPassword);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    private static string ResolveValidFolder(IReadOnlyList<ArchiveEntry> entries, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return string.Empty;

        var normFolder = ArchiveService.NormalizeEntryPath(folder).Trim('/');
        if (string.IsNullOrEmpty(normFolder))
            return string.Empty;

        var prefix = normFolder + "/";
        bool exists = entries.Any(e =>
        {
            var norm = ArchiveService.NormalizeEntryPath(e.NormalizedPath).Trim('/');
            return norm.Equals(normFolder, StringComparison.OrdinalIgnoreCase)
                || norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        });

        return exists ? normFolder : string.Empty;
    }

    private void RefreshFileList()
    {
        if (_currentArchive == null) return;

        bool ko = LocalizationManager.CurrentLanguage == "ko";
        var filter = SearchBox.Text.Trim();
        var rows = new List<ArchiveRowItem>();

        if (!string.IsNullOrEmpty(filter))
        {
            foreach (var e in _currentArchive.Entries)
            {
                if (e.NormalizedPath.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    rows.Add(new ArchiveRowItem
                    {
                        FullPath = e.NormalizedPath,
                        DisplayName = e.NormalizedPath,
                        TypeLabel = ArchiveRowSorter.GetFileTypeLabel(e.Name, e.IsDirectory, isParentLink: false, ko),
                        IsDirectory = e.IsDirectory,
                        Size = e.Size,
                        PackedSize = e.PackedSize,
                        Modified = e.Modified,
                        IsEncrypted = e.IsEncrypted,
                        FileIcon = ShellIconService.GetIcon(e.Name, e.IsDirectory, isParentLink: false)
                    });
                }
            }
        }
        else
        {
            if (!string.IsNullOrEmpty(_currentFolder))
            {
                rows.Add(new ArchiveRowItem
                {
                    FullPath = "..",
                    DisplayName = "..",
                    TypeLabel = string.Empty,
                    IsDirectory = true,
                    IsParentLink = true
                });
            }

            var prefix = string.IsNullOrEmpty(_currentFolder) ? string.Empty : _currentFolder + "/";
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var e in _currentArchive.Entries)
            {
                var norm = ArchiveService.NormalizeEntryPath(e.NormalizedPath).Trim('/');
                if (string.IsNullOrEmpty(norm)) continue;
                if (!string.IsNullOrEmpty(prefix) && !norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var remainder = string.IsNullOrEmpty(prefix) ? norm : norm[prefix.Length..];
                if (string.IsNullOrEmpty(remainder)) continue;

                var slash = remainder.IndexOf('/');
                if (slash >= 0)
                {
                    var dirName = remainder[..slash];
                    var dirFull = prefix + dirName;
                    if (seenDirs.Add(dirFull))
                    {
                        rows.Add(new ArchiveRowItem
                        {
                            FullPath = dirFull,
                            DisplayName = dirName,
                            TypeLabel = ArchiveRowSorter.GetFileTypeLabel(dirName, isDirectory: true, isParentLink: false, ko),
                            IsDirectory = true,
                            Modified = e.Modified,
                            FileIcon = ShellIconService.GetIcon(dirName, isDirectory: true, isParentLink: false)
                        });
                    }
                }
                else if (e.IsDirectory)
                {
                    var dirFull = prefix + remainder;
                    if (seenDirs.Add(dirFull))
                    {
                        rows.Add(new ArchiveRowItem
                        {
                            FullPath = dirFull,
                            DisplayName = remainder,
                            TypeLabel = ArchiveRowSorter.GetFileTypeLabel(remainder, isDirectory: true, isParentLink: false, ko),
                            IsDirectory = true,
                            Modified = e.Modified,
                            FileIcon = ShellIconService.GetIcon(remainder, isDirectory: true, isParentLink: false)
                        });
                    }
                }
                else
                {
                    rows.Add(new ArchiveRowItem
                    {
                        FullPath = norm,
                        DisplayName = remainder,
                        TypeLabel = ArchiveRowSorter.GetFileTypeLabel(remainder, isDirectory: false, isParentLink: false, ko),
                        IsDirectory = false,
                        Size = e.Size,
                        PackedSize = e.PackedSize,
                        Modified = e.Modified,
                        IsEncrypted = e.IsEncrypted,
                        FileIcon = ShellIconService.GetIcon(remainder, isDirectory: false, isParentLink: false)
                    });
                }
            }
        }

        FileListView.ItemsSource = ArchiveRowSorter.Sort(rows, _sortColumn, _sortAscending);
        UpdateSortHeaderIndicators();

        BtnUp.IsEnabled = !string.IsNullOrEmpty(_currentFolder);
        BreadcrumbText.Text = string.IsNullOrEmpty(_currentFolder)
            ? $"/{Path.GetFileName(_currentArchive.FilePath)}"
            : $"/{Path.GetFileName(_currentArchive.FilePath)}/{_currentFolder}";

        long totalSize = _currentArchive.Entries.Where(e => !e.IsDirectory).Sum(e => e.Size);
        long totalPacked = _currentArchive.Entries.Where(e => !e.IsDirectory).Sum(e => e.PackedSize);
        int fileCount = _currentArchive.Entries.Count(e => !e.IsDirectory);
        StatusLeftText.Text = $"{fileCount} {LocalizationManager.Get("StatusItems")} · {FormatHelper.FormatBytes(totalSize)} ({FormatHelper.FormatBytes(totalPacked)})";
        UpdateSelectionButtons();
    }

    private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader header || header.Role == GridViewColumnHeaderRole.Padding)
            return;

        if (header.Tag is not string tag || !Enum.TryParse<ArchiveSortColumn>(tag, out var clicked))
            return;

        if (_sortColumn == clicked)
            _sortAscending = !_sortAscending;
        else
        {
            _sortColumn = clicked;
            _sortAscending = true;
        }

        App.Settings.SortColumn = _sortColumn;
        App.Settings.SortAscending = _sortAscending;
        SettingsService.Save(App.Settings);

        RefreshFileList();
    }

    private void UpdateSortHeaderIndicators()
    {
        void SetHeader(GridViewColumnHeader header, string resKey, ArchiveSortColumn col)
        {
            var baseText = LocalizationManager.Get(resKey);
            header.Content = _sortColumn == col
                ? $"{baseText} {(_sortAscending ? "▲" : "▼")}"
                : baseText;
        }

        SetHeader(ColHeaderName, "ColName", ArchiveSortColumn.Name);
        SetHeader(ColHeaderType, "ColType", ArchiveSortColumn.Type);
        SetHeader(ColHeaderSize, "ColSize", ArchiveSortColumn.Size);
        SetHeader(ColHeaderPacked, "ColPacked", ArchiveSortColumn.PackedSize);
        SetHeader(ColHeaderModified, "ColModified", ArchiveSortColumn.Modified);
    }

    private void UpdateSelectionButtons()
    {
        var selected = GetSelectedEntryPaths();
        BtnExtractSelected.IsEnabled = _currentArchive != null && selected.Count > 0;
        BtnDelete.IsEnabled = _currentArchive != null && BtnAddFiles.IsEnabled && selected.Count > 0;
    }

    private List<string> GetSelectedEntryPaths()
    {
        return FileListView.SelectedItems
            .OfType<ArchiveRowItem>()
            .Where(r => !r.IsParentLink)
            .Select(r => r.FullPath)
            .ToList();
    }

    private async void OnOpenArchive(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Archives (*.zip;*.7z;*.rar;*.tar;*.gz;*.xz;*.zst;*.iso;*.001)|*.zip;*.7z;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.zst;*.iso;*.cbz;*.001|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
            await OpenArchiveAsync(dlg.FileName);
    }

    private async void OnNewCompress(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = LocalizationManager.Get("CompressTitle")
        };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0)
            return;

        await RunCompressDialogAsync(dlg.FileNames);
    }

    private async Task RunCompressDialogAsync(IReadOnlyList<string> sources)
    {
        var dlg = new CompressDialog(sources, App.Settings) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.ResultOptions == null)
            return;

        var opts = dlg.ResultOptions;
        App.Settings.LastCompressFormat = opts.Format switch
        {
            ArchiveFormat.SevenZip => "7z",
            ArchiveFormat.TarGz => "tar.gz",
            ArchiveFormat.Tar => "tar",
            _ => "zip"
        };
        App.Settings.LastCompressionLevel = opts.CompressionLevel;
        SettingsService.Save(App.Settings);

        var progressWin = new ProgressWindow($"{LocalizationManager.Get("ProgressCompressing")} — {Path.GetFileName(opts.OutputPath)}")
        {
            Owner = this
        };
        progressWin.Show();

        try
        {
            await _service.CompressAsync(sources, opts, progressWin.CreateProgress(), progressWin.CancellationToken);
            progressWin.Close();

            var openPath = File.Exists(opts.OutputPath) ? opts.OutputPath : opts.OutputPath + ".001";
            if (File.Exists(openPath))
                await OpenArchiveAsync(openPath, opts.Password);

            CompletionToastWindow.ShowToast(
                LocalizationManager.Get("ToastCompressDone"),
                File.Exists(openPath) ? openPath : opts.OutputPath,
                selectFileInExplorer: true,
                anchorOwner: this);
        }
        catch (OperationCanceledException)
        {
            progressWin.Close();
        }
        catch (Exception ex)
        {
            progressWin.Close();
            MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnExtractSmart(object sender, RoutedEventArgs e)
    {
        if (_currentArchive == null) return;
        await RunExtractAsync(ExtractMode.Smart, customDir: null, selected: null);
    }

    private async void OnExtractTo(object sender, RoutedEventArgs e)
    {
        if (_currentArchive == null) return;
        var dlg = new OpenFolderDialog
        {
            Title = LocalizationManager.Get("BtnExtractTo"),
            InitialDirectory = Path.GetDirectoryName(_currentArchive.FilePath)
        };
        if (dlg.ShowDialog(this) == true)
            await RunExtractAsync(ExtractMode.CustomDirectory, dlg.FolderName, selected: null);
    }

    private async void OnExtractSelected(object sender, RoutedEventArgs e)
    {
        if (_currentArchive == null) return;
        var selected = GetSelectedEntryPaths();
        if (selected.Count == 0) return;

        var dlg = new OpenFolderDialog
        {
            Title = LocalizationManager.Get("BtnExtractSelected"),
            InitialDirectory = Path.GetDirectoryName(_currentArchive.FilePath)
        };
        if (dlg.ShowDialog(this) == true)
            await RunExtractAsync(ExtractMode.CustomDirectory, dlg.FolderName, selected);
    }

    private async Task RunExtractAsync(ExtractMode mode, string? customDir, IReadOnlyList<string>? selected)
    {
        if (_currentArchive == null) return;

        var progressWin = new ProgressWindow($"{LocalizationManager.Get("ProgressExtracting")} — {Path.GetFileName(_currentArchive.FilePath)}")
        {
            Owner = this
        };
        progressWin.Show();

        string? outputDir = null;
        string? password = _currentPassword;
        bool done = false;

        while (!done)
        {
            try
            {
                outputDir = await _service.ExtractAsync(
                    _currentArchive.FilePath,
                    mode,
                    customDestination: customDir,
                    selectedEntries: selected,
                    password: password,
                    codePageOverride: App.Settings.DefaultZipCodePage,
                    onConflict: progressWin.AskConflictOnUiThreadAsync,
                    progress: progressWin.CreateProgress(),
                    ct: progressWin.CancellationToken);
                _currentPassword = password;
                done = true;
            }
            catch (ArchivePasswordRequiredException)
            {
                var pwdDlg = new PasswordDialog { Owner = progressWin };
                if (pwdDlg.ShowDialog() == true)
                    password = pwdDlg.EnteredPassword;
                else
                    break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                MessageBox.Show(progressWin, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
                break;
            }
        }

        progressWin.Close();

        if (done && !string.IsNullOrEmpty(outputDir))
        {
            if (App.Settings.OpenFolderAfterExtract && Directory.Exists(outputDir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{outputDir}\"") { UseShellExecute = true });
            }

            CompletionToastWindow.ShowToast(
                LocalizationManager.Get("ToastExtractDone"),
                outputDir,
                selectFileInExplorer: false,
                anchorOwner: this);
        }
    }

    private async void OnAddFiles(object sender, RoutedEventArgs e)
    {
        if (_currentArchive == null) return;
        var dlg = new OpenFileDialog { Multiselect = true };
        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0)
            return;

        await AddFilesToCurrentArchiveAsync(dlg.FileNames);
    }

    private async Task AddFilesToCurrentArchiveAsync(IReadOnlyList<string> paths)
    {
        if (_currentArchive == null) return;

        var targetFolder = _currentFolder;
        var archivePath = _currentArchive.FilePath;
        var progressWin = new ProgressWindow(LocalizationManager.Get("ProgressCompressing")) { Owner = this };
        progressWin.Show();

        string? password = _currentPassword;
        bool done = false;

        while (!done)
        {
            try
            {
                await _service.AddFilesToArchiveAsync(
                    archivePath,
                    paths,
                    password: password,
                    targetFolder: targetFolder,
                    codePageOverride: App.Settings.DefaultZipCodePage,
                    onConflict: progressWin.AskConflictOnUiThreadAsync,
                    progress: progressWin.CreateProgress(),
                    ct: progressWin.CancellationToken);
                _currentPassword = password;
                done = true;
            }
            catch (ArchivePasswordRequiredException)
            {
                var pwdDlg = new PasswordDialog { Owner = progressWin };
                if (pwdDlg.ShowDialog() == true)
                    password = pwdDlg.EnteredPassword;
                else
                    break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                MessageBox.Show(progressWin, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
                break;
            }
        }

        progressWin.Close();

        if (done)
            await OpenArchiveAsync(archivePath, _currentPassword, preserveFolder: targetFolder);
    }

    private async void OnDeleteSelected(object sender, RoutedEventArgs e)
    {
        if (_currentArchive == null) return;
        var selected = GetSelectedEntryPaths();
        if (selected.Count == 0) return;

        var msg = LocalizationManager.CurrentLanguage == "ko"
            ? $"선택한 {selected.Count}개 항목을 압축 파일에서 삭제할까요?"
            : $"Delete {selected.Count} selected item(s) from archive?";
        if (MessageBox.Show(this, msg, "FZip", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var targetFolder = _currentFolder;
        var archivePath = _currentArchive.FilePath;
        var rawToDelete = ArchiveService.ResolveRawEntryPaths(_currentArchive.Entries, selected);
        var progressWin = new ProgressWindow("Deleting...") { Owner = this };
        progressWin.Show();
        try
        {
            await _service.DeleteEntriesAsync(archivePath, rawToDelete, _currentPassword,
                progressWin.CreateProgress(), progressWin.CancellationToken,
                codePage: _currentArchive.DetectedCodePage);
            progressWin.Close();
            await OpenArchiveAsync(archivePath, _currentPassword, preserveFolder: targetFolder);
        }
        catch (Exception ex)
        {
            progressWin.Close();
            MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialog(App.Settings) { Owner = this };
        dlg.ShowDialog();
        UpdateSortHeaderIndicators();
        RefreshFileList();
    }

    private void OnNavigateUp(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentFolder)) return;
        var slash = _currentFolder.LastIndexOf('/');
        _currentFolder = slash >= 0 ? _currentFolder[..slash] : string.Empty;
        RefreshFileList();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholderText.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshFileList();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionButtons();

    private async void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_currentArchive == null || FileListView.SelectedItem is not ArchiveRowItem item)
            return;

        if (item.IsParentLink)
        {
            OnNavigateUp(sender, e);
            return;
        }

        if (item.IsDirectory)
        {
            _currentFolder = item.FullPath;
            SearchBox.Text = string.Empty;
            RefreshFileList();
            return;
        }

        string? password = _currentPassword;
        while (true)
        {
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var rawEntry = ArchiveService.ResolveRawEntryPaths(_currentArchive.Entries, [item.FullPath]).FirstOrDefault()
                    ?? item.FullPath;
                var tempFile = await _service.ExtractSingleEntryToTempAsync(
                    _currentArchive.FilePath, rawEntry, password, App.Settings.DefaultZipCodePage);
                _currentPassword = password;
                var dir = Path.GetDirectoryName(tempFile);
                if (!string.IsNullOrEmpty(dir)) DragDropHelper.TrackPreviewTempFolder(dir);
                Process.Start(new ProcessStartInfo(tempFile) { UseShellExecute = true });
                break;
            }
            catch (ArchivePasswordRequiredException)
            {
                Mouse.OverrideCursor = null;
                var pwdDlg = new PasswordDialog { Owner = this };
                if (pwdDlg.ShowDialog() == true)
                    password = pwdDlg.EnteredPassword;
                else
                    break;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
                break;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back)
            OnNavigateUp(sender, e);
        else if (e.Key == Key.Delete && BtnDelete.IsEnabled)
            OnDeleteSelected(sender, e);
    }

    // ── Bidirectional Drag & Drop: Explorer -> App ──────────────────────
    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (_isDraggingOut)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (_isDraggingOut || !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0)
            return;

        if (dropped.Length == 1 && File.Exists(dropped[0]) && ArchiveService.IsSupportedArchive(dropped[0]))
        {
            await OpenArchiveAsync(dropped[0]);
            return;
        }

        if (_currentArchive != null && BtnAddFiles.IsEnabled)
            await AddFilesToCurrentArchiveAsync(dropped);
        else
            await RunCompressDialogAsync(dropped);
    }

    // ── Bidirectional Drag & Drop: App -> Explorer ──────────────────────
    private void OnListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _canStartDrag = false;
        _pendingSingleSelectItem = null;

        if (e.ClickCount != 1)
            return;

        var listViewItem = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
        if (listViewItem?.DataContext is not ArchiveRowItem row || row.IsParentLink)
            return;

        _dragStartPoint = e.GetPosition(null);
        _canStartDrag = true;

        // Preserve multi-selection when the user clicks an already-selected row to drag all selected items
        if (listViewItem.IsSelected && FileListView.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _pendingSingleSelectItem = row;
            e.Handled = true;
        }
    }

    private void OnListPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _canStartDrag = false;

        if (_pendingSingleSelectItem != null)
        {
            var clickedRow = _pendingSingleSelectItem;
            _pendingSingleSelectItem = null;
            FileListView.SelectedItems.Clear();
            FileListView.SelectedItem = clickedRow;
        }
    }

    private void OnListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !_canStartDrag || _isDraggingOut || _currentArchive == null)
            return;

        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var selectedItems = FileListView.SelectedItems
            .OfType<ArchiveRowItem>()
            .Where(r => !r.IsParentLink)
            .Select(r => new DragOutItem(r.FullPath, r.IsDirectory))
            .ToList();
        if (selectedItems.Count == 0)
            return;

        _canStartDrag = false;
        _pendingSingleSelectItem = null;

        // If any selected entry is encrypted and password is not yet entered, prompt before starting OLE drag
        if (string.IsNullOrEmpty(_currentPassword) && HasEncryptedSelection(_currentArchive.Entries, selectedItems))
        {
            var pwdDlg = new PasswordDialog { Owner = this };
            if (pwdDlg.ShowDialog() == true)
            {
                _currentPassword = pwdDlg.EnteredPassword;
                StatusLeftText.Text = LocalizationManager.CurrentLanguage == "ko"
                    ? "암호가 설정되었습니다. 항목을 다시 드래그하세요."
                    : "Password set. Please drag the item(s) again.";
            }
            return;
        }

        _isDraggingOut = true;
        try
        {
            DragDropHelper.StartDragOut(
                FileListView,
                _service,
                _currentArchive,
                selectedItems,
                _currentPassword);
        }
        catch (ArchivePasswordRequiredException)
        {
            _currentPassword = null;
            var pwdDlg = new PasswordDialog { Owner = this };
            if (pwdDlg.ShowDialog() == true)
            {
                _currentPassword = pwdDlg.EnteredPassword;
                StatusLeftText.Text = LocalizationManager.CurrentLanguage == "ko"
                    ? "암호가 설정되었습니다. 항목을 다시 드래그하세요."
                    : "Password set. Please drag the item(s) again.";
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isDraggingOut = false;
        }
    }

    private static bool HasEncryptedSelection(IReadOnlyList<ArchiveEntry> entries, IReadOnlyList<DragOutItem> selectedItems)
    {
        foreach (var sel in selectedItems)
        {
            var normSel = ArchiveService.NormalizeEntryPath(sel.NormalizedPath).Trim('/');
            var prefix = normSel + "/";
            foreach (var entry in entries)
            {
                if (!entry.IsEncrypted) continue;
                var norm = ArchiveService.NormalizeEntryPath(entry.NormalizedPath).Trim('/');
                if (norm.Equals(normSel, StringComparison.OrdinalIgnoreCase) ||
                    norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match)
                return match;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}
