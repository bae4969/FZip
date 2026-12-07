using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FZip.App.Services;
using FZip.Core.Config;
using FZip.Core.Engine;
using FZip.Core.Integration;
using FZip.Core.Models;
using FZip.Core.Update;

namespace FZip.App.Views;

public partial class SettingsDialog : Window
{
    private readonly AppSettings _settings;
    private bool _initializing = true;
    private string _activeTab = "General";
    private UpdateCheckResult? _latestRelease;

    public SettingsDialog(AppSettings settings)
    {
        InitializeComponent();
        ThemeManager.ApplyWindowTitleBar(this);
        _settings = settings;

        ThemeCombo.SelectedIndex = settings.Theme switch
        {
            ThemePreference.Light => 1,
            ThemePreference.System => 2,
            _ => 0
        };
        LangCombo.SelectedIndex = settings.Language.Equals("en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        OpenFolderCheck.IsChecked = settings.OpenFolderAfterExtract;
        EncodingCombo.SelectedIndex = settings.DefaultZipCodePage switch
        {
            65001 => 1,
            949 => 2,
            932 => 3,
            _ => 0
        };

        LicenseBox.Text = SevenZipLocator.ReadThirdPartyLicenseText();
        ConfigPathInfoMark.ToolTip = SettingsService.GetSettingsFilePath();
        var verStr = UpdateService.GetCurrentVersionString();
        HeaderVersionText.Text = verStr;
        CurrentVersionText.Text = $"FZip {verStr}";
        _initializing = false;

        ApplyActiveTab("General");
        Loaded += async (_, _) => await RefreshIntegrationStatusAsync();
        Activated += (_, _) =>
        {
            if (IsLoaded && _activeTab == "Integration")
                RefreshAssociationStatusUi();
        };
    }

    private string CurrentExePath => Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "FZip.exe";

    private void OnSelectTab(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tab)
            ApplyActiveTab(tab);
    }

    private void ApplyActiveTab(string tab)
    {
        _activeTab = tab;
        PanelGeneral.Visibility = tab == "General" ? Visibility.Visible : Visibility.Collapsed;
        PanelIntegration.Visibility = tab == "Integration" ? Visibility.Visible : Visibility.Collapsed;
        PanelAbout.Visibility = tab == "About" ? Visibility.Visible : Visibility.Collapsed;

        StyleTabButton(TabBtnGeneral, tab == "General");
        StyleTabButton(TabBtnIntegration, tab == "Integration");
        StyleTabButton(TabBtnAbout, tab == "About");

        if (tab == "Integration" && IsLoaded)
            RefreshAssociationStatusUi();
    }

    private void StyleTabButton(Button btn, bool active)
    {
        btn.Style = (Style)FindResource(active ? "SecondaryButton" : "GhostButton");
        if (active)
        {
            btn.Background = (Brush)FindResource("BaeAccentTint");
            btn.Foreground = (Brush)FindResource("BaeAccentFg");
            btn.BorderBrush = (Brush)FindResource("BaeBorderHover");
            btn.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            btn.ClearValue(BackgroundProperty);
            btn.ClearValue(ForegroundProperty);
            btn.ClearValue(BorderBrushProperty);
            btn.FontWeight = FontWeights.Normal;
        }
    }

    private async Task RefreshIntegrationStatusAsync()
    {
        RefreshAssociationStatusUi();
        bool legacy = LegacyContextMenuService.IsRegistered();
        bool win11 = await Win11ContextMenuService.IsRegisteredAsync();

        SetStatusBadge(BadgeLegacy, BadgeLegacyText, legacy);
        SetStatusBadge(BadgeWin11, BadgeWin11Text, win11);
    }

    private IReadOnlyList<ExtensionAssociationStatus> RefreshAssociationStatusUi()
    {
        var statuses = FileAssociationService.GetExtensionStatuses();
        bool ko = LocalizationManager.CurrentLanguage == "ko";
        int total = statuses.Count;
        int effectiveCount = statuses.Count(s => s.IsEffectiveDefaultFZip);
        int registeredCount = statuses.Count(s => s.IsRegisteredByFZip);

        if (effectiveCount == total && total > 0)
        {
            var successColor = (Color)FindResource("BaeSuccessColor");
            BadgeAssoc.Background = new SolidColorBrush(Color.FromArgb(38, successColor.R, successColor.G, successColor.B));
            BadgeAssocText.Foreground = (Brush)FindResource("BaeSuccess");
            BadgeAssocText.Text = ko ? $"● {effectiveCount}/{total} 연결됨" : $"● {effectiveCount}/{total} linked";
        }
        else if (registeredCount > 0 || effectiveCount > 0)
        {
            var warnColor = (Color)FindResource("BaeWarnColor");
            BadgeAssoc.Background = new SolidColorBrush(Color.FromArgb(32, warnColor.R, warnColor.G, warnColor.B));
            BadgeAssocText.Foreground = (Brush)FindResource("BaeWarn");
            BadgeAssocText.Text = ko ? $"● {effectiveCount}/{total} 연결됨" : $"● {effectiveCount}/{total} linked";
        }
        else
        {
            BadgeAssoc.Background = (Brush)FindResource("BaeSurfaceAlt");
            BadgeAssocText.Foreground = (Brush)FindResource("BaeTextDim");
            BadgeAssocText.Text = "○ " + LocalizationManager.Get("StatusNotRegistered");
        }

        BadgeAssoc.ToolTip = BuildAssociationSummaryTooltip(statuses, ko);
        return statuses;
    }

    private static string BuildAssociationSummaryTooltip(IReadOnlyList<ExtensionAssociationStatus> statuses, bool ko)
    {
        var lines = new List<string>();
        var linked = statuses.Where(s => s.IsEffectiveDefaultFZip).Select(s => s.Extension).ToList();
        var locked = statuses.Where(s => s.IsLockedByOtherApp)
            .Select(s => $"{s.Extension} ({FileAssociationService.FormatProgIdDisplayName(s.EffectiveProgId, ko)})")
            .ToList();
        var unassigned = statuses.Where(s => !s.IsEffectiveDefaultFZip && !s.IsLockedByOtherApp)
            .Select(s => s.Extension)
            .ToList();

        if (linked.Count > 0)
            lines.Add(ko ? $"FZip 연결 ({linked.Count}): {string.Join(", ", linked)}"
                         : $"Linked to FZip ({linked.Count}): {string.Join(", ", linked)}");
        if (locked.Count > 0)
            lines.Add(ko ? $"다른 앱 고정 ({locked.Count}): {string.Join(", ", locked)}"
                         : $"Locked to other app ({locked.Count}): {string.Join(", ", locked)}");
        if (unassigned.Count > 0)
            lines.Add(ko ? $"미연결 ({unassigned.Count}): {string.Join(", ", unassigned)}"
                         : $"Unassigned ({unassigned.Count}): {string.Join(", ", unassigned)}");

        return string.Join("\n", lines);
    }

    private void SetStatusBadge(Border badge, TextBlock label, bool registered)
    {
        if (registered)
        {
            var successColor = (Color)FindResource("BaeSuccessColor");
            badge.Background = new SolidColorBrush(Color.FromArgb(38, successColor.R, successColor.G, successColor.B));
            label.Foreground = (Brush)FindResource("BaeSuccess");
            label.Text = "● " + LocalizationManager.Get("StatusRegistered");
        }
        else
        {
            badge.Background = (Brush)FindResource("BaeSurfaceAlt");
            label.Foreground = (Brush)FindResource("BaeTextDim");
            label.Text = "○ " + LocalizationManager.Get("StatusNotRegistered");
        }
    }

    private async void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        var tag = (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        _settings.Theme = tag switch
        {
            "Light" => ThemePreference.Light,
            "System" => ThemePreference.System,
            _ => ThemePreference.Dark
        };
        ThemeManager.ApplyTheme(_settings.Theme);
        SettingsService.Save(_settings);
        ApplyActiveTab(_activeTab);
        await RefreshIntegrationStatusAsync();
    }

    private async void OnLangChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        var tag = (LangCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "ko";
        _settings.Language = tag;
        LocalizationManager.ApplyLanguage(tag);
        SettingsService.Save(_settings);
        await RefreshIntegrationStatusAsync();
    }

    private void ShowIntegrationFeedback(string message)
    {
        IntegrationFeedbackText.Text = message;
        IntegrationFeedbackText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnConnectAllAssoc(object sender, RoutedEventArgs e)
    {
        try
        {
            FileAssociationService.RegisterAll(CurrentExePath);
            var statuses = RefreshAssociationStatusUi();
            int total = statuses.Count;
            int linked = statuses.Count(s => s.IsEffectiveDefaultFZip);
            int locked = statuses.Count(s => s.IsLockedByOtherApp);
            bool ko = LocalizationManager.CurrentLanguage == "ko";

            if (locked == 0)
            {
                ShowIntegrationFeedback(ko
                    ? $"모든 확장자({total}개)가 FZip으로 연결되었습니다."
                    : $"All {total} extensions are now linked to FZip.");
            }
            else
            {
                FileAssociationService.OpenWindowsDefaultAppsSettings();
                ShowIntegrationFeedback(ko
                    ? $"{total}개 확장자를 등록했습니다(즉시 연결 {linked}개). 다른 앱에 고정된 {locked}개 확장자는 열린 Windows 기본 앱 창에서 FZip으로 지정해 주세요."
                    : $"Registered all {total} extensions ({linked} linked immediately). Assign the remaining {locked} app-locked extension(s) to FZip in Windows Default Apps.");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnUnregisterAssoc(object sender, RoutedEventArgs e)
    {
        FileAssociationService.Unregister();
        RefreshAssociationStatusUi();
        ShowIntegrationFeedback(LocalizationManager.CurrentLanguage == "ko"
            ? "확장자 연결이 해제되었습니다."
            : "File associations removed.");
    }

    private void OnOpenDefaultApps(object sender, RoutedEventArgs e) =>
        FileAssociationService.OpenWindowsDefaultAppsSettings();

    private async void OnRegisterLegacy(object sender, RoutedEventArgs e)
    {
        LegacyContextMenuService.Register(CurrentExePath, LocalizationManager.CurrentLanguage == "ko");
        await RefreshIntegrationStatusAsync();
        ShowIntegrationFeedback(LocalizationManager.CurrentLanguage == "ko"
            ? "구형 우클릭 메뉴가 등록되었습니다."
            : "Classic context menu registered.");
    }

    private async void OnUnregisterLegacy(object sender, RoutedEventArgs e)
    {
        LegacyContextMenuService.Unregister();
        await RefreshIntegrationStatusAsync();
        ShowIntegrationFeedback(LocalizationManager.CurrentLanguage == "ko"
            ? "구형 우클릭 메뉴가 해제되었습니다."
            : "Classic context menu removed.");
    }

    private async void OnRegisterWin11(object sender, RoutedEventArgs e)
    {
        BtnRegWin11.IsEnabled = false;
        ShowIntegrationFeedback(LocalizationManager.CurrentLanguage == "ko"
            ? "Windows 11 신형 메뉴 등록 중..."
            : "Registering Win11 modern menu...");
        try
        {
            var res = await Win11ContextMenuService.RegisterAsync(CurrentExePath, LocalizationManager.CurrentLanguage == "ko");
            LegacyContextMenuService.Register(CurrentExePath, LocalizationManager.CurrentLanguage == "ko");
            await RefreshIntegrationStatusAsync();
            ShowIntegrationFeedback(res.Message);
            if (!res.Success)
                MessageBox.Show(this, res.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BtnRegWin11.IsEnabled = true;
        }
    }

    private async void OnUnregisterWin11(object sender, RoutedEventArgs e)
    {
        BtnUnregWin11.IsEnabled = false;
        try
        {
            var res = await Win11ContextMenuService.UnregisterAsync();
            await RefreshIntegrationStatusAsync();
            ShowIntegrationFeedback(res.Message);
        }
        finally
        {
            BtnUnregWin11.IsEnabled = true;
        }
    }

    private void OnTrustCert(object sender, RoutedEventArgs e)
    {
        try
        {
            Win11ContextMenuService.InstallCertificateWithElevation();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.Visibility = Visibility.Collapsed;
        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.Foreground = (Brush)FindResource("BaeTextMuted");
        UpdateStatusText.Text = LocalizationManager.Get("UpdateChecking");

        try
        {
            var result = await UpdateService.CheckForUpdateAsync();
            _latestRelease = result;

            if (result.IsUpdateAvailable)
            {
                UpdateStatusText.Foreground = (Brush)FindResource("BaeAccentFg");
                UpdateStatusText.Text = LocalizationManager.CurrentLanguage == "ko"
                    ? $"새 버전 {result.LatestTag}이 있습니다! (현재 {UpdateService.GetCurrentVersionString()})"
                    : $"New version {result.LatestTag} available! (current {UpdateService.GetCurrentVersionString()})";

                if (!string.IsNullOrEmpty(result.ExeDownloadUrl))
                    BtnInstallUpdate.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatusText.Foreground = (Brush)FindResource("BaeSuccess");
                UpdateStatusText.Text = $"{LocalizationManager.Get("UpdateUpToDate")} ({result.LatestTag})";
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Foreground = (Brush)FindResource("BaeDanger");
            UpdateStatusText.Text = LocalizationManager.CurrentLanguage == "ko"
                ? $"업데이트 확인 실패: {ex.Message}"
                : $"Update check failed: {ex.Message}";
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_latestRelease == null) return;

        var exePath = CurrentExePath;
        if (!UpdateService.CanWriteBesideExecutable(exePath))
        {
            MessageBox.Show(this,
                LocalizationManager.CurrentLanguage == "ko"
                    ? "현재 실행 폴더에 쓰기 권한이 없어 자동 교체할 수 없습니다. GitHub 릴리즈 페이지를 열어드립니다."
                    : "No write permission in the executable directory. Opening GitHub Releases instead.",
                "FZip", MessageBoxButton.OK, MessageBoxImage.Information);
            Process.Start(new ProcessStartInfo(_latestRelease.ReleasePageUrl) { UseShellExecute = true });
            return;
        }

        BtnCheckUpdate.IsEnabled = false;
        BtnInstallUpdate.IsEnabled = false;
        UpdateProgressBar.Value = 0;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateStatusText.Foreground = (Brush)FindResource("BaeTextMuted");
        UpdateStatusText.Text = LocalizationManager.Get("UpdateDownloading");

        try
        {
            var progress = new Progress<double>(pct => UpdateProgressBar.Value = pct);
            var staged = await UpdateService.DownloadAndVerifyUpdateAsync(_latestRelease, exePath, progress);
            UpdateService.LaunchSelfReplaceScript(exePath, staged);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Foreground = (Brush)FindResource("BaeDanger");
            UpdateStatusText.Text = ex.Message;
            BtnCheckUpdate.IsEnabled = true;
            BtnInstallUpdate.IsEnabled = true;
        }
    }

    private void OnOpenReleases(object sender, RoutedEventArgs e)
    {
        var url = _latestRelease?.ReleasePageUrl ?? UpdateService.ReleasesWebUrl;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        _settings.OpenFolderAfterExtract = OpenFolderCheck.IsChecked == true;
        var encTag = (EncodingCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        _settings.DefaultZipCodePage = int.TryParse(encTag, out var cp) ? cp : null;
        SettingsService.Save(_settings);
        Close();
    }
}
