using System.IO;
using System.Windows;
using System.Windows.Controls;
using FZip.App.Services;
using FZip.Core.Engine;
using FZip.Core.Models;
using Microsoft.Win32;

namespace FZip.App.Views;

public partial class CompressDialog : Window
{
    private readonly IReadOnlyList<string> _sources;
    public CompressOptions? ResultOptions { get; private set; }

    public CompressDialog(IReadOnlyList<string> sourcePaths, AppSettings settings)
    {
        InitializeComponent();
        ThemeManager.ApplyWindowTitleBar(this);
        _sources = sourcePaths;

        SourceCountText.Text = LocalizationManager.CurrentLanguage == "ko"
            ? $"압축 대상: {sourcePaths.Count}개 항목"
            : $"Sources: {sourcePaths.Count} item(s)";
        SourcePreviewText.Text = string.Join(", ", sourcePaths.Select(Path.GetFileName));

        FormatCombo.SelectedIndex = settings.LastCompressFormat.ToLowerInvariant() switch
        {
            "7z" => 1,
            "tar.gz" => 2,
            "tar" => 3,
            _ => 0
        };
        LevelCombo.SelectedIndex = settings.LastCompressionLevel switch
        {
            0 => 0,
            1 => 1,
            7 => 3,
            9 => 4,
            _ => 2
        };
        SplitCombo.SelectedIndex = 0;

        OutputPathBox.Text = SuggestOutputPath(sourcePaths, SelectedFormat());
        UpdateFormatDependentControls();
    }

    private ArchiveFormat SelectedFormat() =>
        ((FormatCombo.SelectedItem as ComboBoxItem)?.Tag as string) switch
        {
            "7z" => ArchiveFormat.SevenZip,
            "tar.gz" => ArchiveFormat.TarGz,
            "tar" => ArchiveFormat.Tar,
            _ => ArchiveFormat.Zip
        };

    private static string GetExtensionForFormat(ArchiveFormat format) => format switch
    {
        ArchiveFormat.SevenZip => ".7z",
        ArchiveFormat.TarGz => ".tar.gz",
        ArchiveFormat.Tar => ".tar",
        _ => ".zip"
    };

    private static string SuggestOutputPath(IReadOnlyList<string> sources, ArchiveFormat format)
    {
        var ext = GetExtensionForFormat(format);
        var first = Path.GetFullPath(sources[0]);
        var dir = Path.GetDirectoryName(first) ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        string baseName;
        if (sources.Count == 1)
        {
            baseName = Directory.Exists(first)
                ? Path.GetFileName(first.TrimEnd(Path.DirectorySeparatorChar))
                : Path.GetFileNameWithoutExtension(first);
        }
        else
        {
            baseName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "Archive";
        }

        return Path.Combine(dir, baseName + ext);
    }

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        var current = OutputPathBox.Text.Trim();
        var ext = GetExtensionForFormat(SelectedFormat());
        if (!string.IsNullOrEmpty(current))
        {
            var dir = Path.GetDirectoryName(current) ?? string.Empty;
            var cleanBase = ArchiveService.GetCleanArchiveBaseName(current);
            OutputPathBox.Text = string.IsNullOrEmpty(dir) ? cleanBase + ext : Path.Combine(dir, cleanBase + ext);
        }
        UpdateFormatDependentControls();
    }

    private void UpdateFormatDependentControls()
    {
        if (EncryptHeadersCheck == null || SplitCombo == null || PasswordBox == null || LevelCombo == null)
            return;

        var fmt = SelectedFormat();
        bool supportsPassword = fmt is ArchiveFormat.Zip or ArchiveFormat.SevenZip;
        bool supportsSplit = fmt is ArchiveFormat.Zip or ArchiveFormat.SevenZip;
        bool supportsLevel = fmt != ArchiveFormat.Tar;

        LevelCombo.IsEnabled = supportsLevel;
        PasswordBox.IsEnabled = supportsPassword;
        if (!supportsPassword) PasswordBox.Clear();

        EncryptHeadersCheck.IsEnabled = fmt == ArchiveFormat.SevenZip;
        if (fmt != ArchiveFormat.SevenZip) EncryptHeadersCheck.IsChecked = false;

        SplitCombo.IsEnabled = supportsSplit;
        if (!supportsSplit)
        {
            SplitCombo.SelectedIndex = 0;
            CustomSplitBox.IsEnabled = false;
            CustomSplitBox.Clear();
        }
    }

    private void OnSplitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomSplitBox == null) return;
        bool isCustom = SplitCombo.IsEnabled && (SplitCombo.SelectedItem as ComboBoxItem)?.Tag as string == "custom";
        CustomSplitBox.IsEnabled = isCustom;
        if (isCustom) CustomSplitBox.Focus();
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var fmt = SelectedFormat();
        var dlg = new SaveFileDialog
        {
            Filter = "ZIP Archive (*.zip)|*.zip|7-Zip Archive (*.7z)|*.7z|TAR.GZ Archive (*.tar.gz)|*.tar.gz|TAR Archive (*.tar)|*.tar",
            FilterIndex = fmt switch
            {
                ArchiveFormat.SevenZip => 2,
                ArchiveFormat.TarGz => 3,
                ArchiveFormat.Tar => 4,
                _ => 1
            },
            FileName = Path.GetFileName(OutputPathBox.Text),
            InitialDirectory = Path.GetDirectoryName(OutputPathBox.Text)
        };
        if (dlg.ShowDialog(this) == true)
        {
            OutputPathBox.Text = dlg.FileName;
            if (dlg.FileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
                FormatCombo.SelectedIndex = 2;
            else if (dlg.FileName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                FormatCombo.SelectedIndex = 3;
            else if (dlg.FileName.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                FormatCombo.SelectedIndex = 1;
            else if (dlg.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                FormatCombo.SelectedIndex = 0;
        }
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        var outPath = OutputPathBox.Text.Trim();
        if (string.IsNullOrEmpty(outPath)) return;

        var fmt = SelectedFormat();
        var levelTag = (LevelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "5";
        int level = int.TryParse(levelTag, out var lv) ? lv : 5;

        string? split = null;
        if (SplitCombo.IsEnabled)
        {
            var splitTag = (SplitCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
            split = splitTag == "custom" ? CustomSplitBox.Text.Trim() : splitTag;
            if (string.IsNullOrWhiteSpace(split)) split = null;
        }

        ResultOptions = new CompressOptions
        {
            OutputPath = outPath,
            Format = fmt,
            CompressionLevel = level,
            Password = PasswordBox.IsEnabled && !string.IsNullOrEmpty(PasswordBox.Password) ? PasswordBox.Password : null,
            EncryptHeaders = fmt == ArchiveFormat.SevenZip && EncryptHeadersCheck.IsChecked == true,
            SplitVolumeSize = split
        };

        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
