using System.Diagnostics;
using System.IO;
using System.Windows;
using FZip.App.Services;
using FZip.App.Views;
using FZip.Core.Config;
using FZip.Core.Engine;
using FZip.Core.Integration;
using FZip.Core.Models;

namespace FZip.App;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Settings = SettingsService.Load();
        ThemeManager.ApplyTheme(Settings.Theme);
        LocalizationManager.ApplyLanguage(Settings.Language);

        var args = e.Args;
        if (args.Length >= 2)
        {
            var cmd = args[0].ToLowerInvariant();
            var targets = args.Skip(1).Where(p => File.Exists(p) || Directory.Exists(p)).ToList();

            switch (cmd)
            {
                case "--smart-extract":
                    await RunCliExtractAsync(targets, ExtractMode.Smart);
                    Shutdown();
                    return;
                case "--extract-here":
                    await RunCliExtractAsync(targets, ExtractMode.Here);
                    Shutdown();
                    return;
                case "--extract-folder":
                    await RunCliExtractAsync(targets, ExtractMode.SubFolder);
                    Shutdown();
                    return;
                case "--compress":
                    await RunCliCompressAsync(targets);
                    Shutdown();
                    return;
            }
        }

        // Standard GUI viewer launch (optionally with an archive path)
        string? initialArchive = args.FirstOrDefault(File.Exists);
        var main = new MainWindow(initialArchive);
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();

        // Keep already-registered integrations (Win11 DLL, extension icons, exe path) synced after updates
        // and sweep stale drag-out temp folders from previous sessions
        _ = Task.Run(async () =>
        {
            DragDropHelper.CleanupStaleDragTempFolders();

            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;
            bool ko = !Settings.Language.Equals("en", StringComparison.OrdinalIgnoreCase);

            FileAssociationService.SyncIfRegistered(exePath);
            if (LegacyContextMenuService.IsRegistered())
                LegacyContextMenuService.Register(exePath, ko);
            await Win11ContextMenuService.SyncInstalledShellIfNeededAsync(exePath, ko);
        });
    }

    private static async Task RunCliExtractAsync(IReadOnlyList<string> archivePaths, ExtractMode mode)
    {
        if (archivePaths.Count == 0) return;

        var service = new ArchiveService(Settings.CustomSevenZipPath);
        string? lastOutputDir = null;

        foreach (var archive in archivePaths)
        {
            var title = $"{LocalizationManager.Get("ProgressExtracting")} — {Path.GetFileName(archive)}";
            var progressWin = new ProgressWindow(title);
            progressWin.Show();

            string? password = null;
            bool done = false;

            while (!done)
            {
                try
                {
                    lastOutputDir = await service.ExtractAsync(
                        archive,
                        mode,
                        password: password,
                        codePageOverride: Settings.DefaultZipCodePage,
                        onConflict: progressWin.AskConflictOnUiThreadAsync,
                        progress: progressWin.CreateProgress(),
                        ct: progressWin.CancellationToken);
                    done = true;
                }
                catch (ArchivePasswordRequiredException)
                {
                    var pwdDlg = new PasswordDialog { Owner = progressWin };
                    if (pwdDlg.ShowDialog() == true)
                    {
                        password = pwdDlg.EnteredPassword;
                    }
                    else
                    {
                        break;
                    }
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
        }

        if (!string.IsNullOrEmpty(lastOutputDir) && Directory.Exists(lastOutputDir))
        {
            if (Settings.OpenFolderAfterExtract)
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{lastOutputDir}\"") { UseShellExecute = true });

            await CompletionToastWindow.ShowToastAndWaitAsync(
                LocalizationManager.Get("ToastExtractDone"),
                lastOutputDir,
                selectFileInExplorer: false);
        }
    }

    private static async Task RunCliCompressAsync(IReadOnlyList<string> sourcePaths)
    {
        if (sourcePaths.Count == 0) return;

        var dlg = new CompressDialog(sourcePaths, Settings);
        if (dlg.ShowDialog() != true || dlg.ResultOptions == null)
            return;

        var opts = dlg.ResultOptions;
        Settings.LastCompressFormat = opts.Format switch
        {
            ArchiveFormat.SevenZip => "7z",
            ArchiveFormat.TarGz => "tar.gz",
            ArchiveFormat.Tar => "tar",
            _ => "zip"
        };
        Settings.LastCompressionLevel = opts.CompressionLevel;
        SettingsService.Save(Settings);

        var progressWin = new ProgressWindow($"{LocalizationManager.Get("ProgressCompressing")} — {Path.GetFileName(opts.OutputPath)}");
        progressWin.Show();

        bool succeeded = false;
        try
        {
            var service = new ArchiveService(Settings.CustomSevenZipPath);
            await service.CompressAsync(sourcePaths, opts, progressWin.CreateProgress(), progressWin.CancellationToken);
            succeeded = true;
        }
        catch (OperationCanceledException)
        {
            // User cancelled cleanly
        }
        catch (Exception ex)
        {
            MessageBox.Show(progressWin, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            progressWin.Close();
        }

        if (succeeded)
        {
            var createdPath = File.Exists(opts.OutputPath) ? opts.OutputPath : opts.OutputPath + ".001";
            await CompletionToastWindow.ShowToastAndWaitAsync(
                LocalizationManager.Get("ToastCompressDone"),
                File.Exists(createdPath) ? createdPath : opts.OutputPath,
                selectFileInExplorer: true);
        }
    }
}
