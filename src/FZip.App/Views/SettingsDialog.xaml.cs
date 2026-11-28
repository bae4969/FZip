using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FZip.App.Services;
using FZip.Core.Config;
using FZip.Core.Engine;
using FZip.Core.Integration;
using FZip.Core.Models;

namespace FZip.App.Views;

public partial class SettingsDialog : Window
{
    private readonly AppSettings _settings;
    private bool _initializing = true;
    private string _activeTab = "General";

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
        ConfigPathText.Text = SettingsService.GetSettingsFilePath();
        _initializing = false;

        ApplyActiveTab("General");
        Loaded += async (_, _) => await RefreshIntegrationStatusAsync();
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
        bool assoc = FileAssociationService.IsRegistered();
        bool legacy = LegacyContextMenuService.IsRegistered();
        bool win11 = await Win11ContextMenuService.IsRegisteredAsync();

        SetStatusBadge(BadgeAssoc, BadgeAssocText, assoc);
        SetStatusBadge(BadgeLegacy, BadgeLegacyText, legacy);
        SetStatusBadge(BadgeWin11, BadgeWin11Text, win11);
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

    private async void OnRegisterAssoc(object sender, RoutedEventArgs e)
    {
        try
        {
            FileAssociationService.Register(CurrentExePath);
            await RefreshIntegrationStatusAsync();
            IntegrationFeedbackText.Text = LocalizationManager.CurrentLanguage == "ko"
                ? "확장자가 등록되었습니다. 이미 다른 앱에 고정된 확장자(.zip 등)는 '기본 앱' 버튼에서 지정해 주세요."
                : "Extensions registered. Use 'Default Apps' for extensions already locked to another app.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "FZip", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnUnregisterAssoc(object sender, RoutedEventArgs e)
    {
        FileAssociationService.Unregister();
        await RefreshIntegrationStatusAsync();
        IntegrationFeedbackText.Text = LocalizationManager.CurrentLanguage == "ko"
            ? "확장자 연결이 해제되었습니다."
            : "File associations removed.";
    }

    private void OnOpenDefaultApps(object sender, RoutedEventArgs e) =>
        FileAssociationService.OpenWindowsDefaultAppsSettings();

    private async void OnRegisterLegacy(object sender, RoutedEventArgs e)
    {
        LegacyContextMenuService.Register(CurrentExePath, LocalizationManager.CurrentLanguage == "ko");
        await RefreshIntegrationStatusAsync();
        IntegrationFeedbackText.Text = LocalizationManager.CurrentLanguage == "ko"
            ? "구형 우클릭 메뉴가 등록되었습니다."
            : "Classic context menu registered.";
    }

    private async void OnUnregisterLegacy(object sender, RoutedEventArgs e)
    {
        LegacyContextMenuService.Unregister();
        await RefreshIntegrationStatusAsync();
        IntegrationFeedbackText.Text = LocalizationManager.CurrentLanguage == "ko"
            ? "구형 우클릭 메뉴가 해제되었습니다."
            : "Classic context menu removed.";
    }

    private async void OnRegisterWin11(object sender, RoutedEventArgs e)
    {
        BtnRegWin11.IsEnabled = false;
        IntegrationFeedbackText.Text = LocalizationManager.CurrentLanguage == "ko"
            ? "Windows 11 신형 메뉴 등록 중..."
            : "Registering Win11 modern menu...";
        try
        {
            var res = await Win11ContextMenuService.RegisterAsync(CurrentExePath, LocalizationManager.CurrentLanguage == "ko");
            LegacyContextMenuService.Register(CurrentExePath, LocalizationManager.CurrentLanguage == "ko");
            await RefreshIntegrationStatusAsync();
            IntegrationFeedbackText.Text = res.Message;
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
            IntegrationFeedbackText.Text = res.Message;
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

    private void OnClose(object sender, RoutedEventArgs e)
    {
        _settings.OpenFolderAfterExtract = OpenFolderCheck.IsChecked == true;
        var encTag = (EncodingCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        _settings.DefaultZipCodePage = int.TryParse(encTag, out var cp) ? cp : null;
        SettingsService.Save(_settings);
        Close();
    }
}
