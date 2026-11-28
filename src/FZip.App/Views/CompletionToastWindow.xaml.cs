using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FZip.App.Services;

namespace FZip.App.Views;

public partial class CompletionToastWindow : Window
{
    private readonly DispatcherTimer _dismissTimer;
    private readonly string? _targetPath;
    private readonly bool _selectFileInExplorer;
    private readonly TaskCompletionSource _closedTcs = new();
    private bool _closing;

    private CompletionToastWindow(string title, string? targetPath, bool selectFileInExplorer, Window? anchorOwner)
    {
        InitializeComponent();
        _targetPath = targetPath;
        _selectFileInExplorer = selectFileInExplorer;

        TitleText.Text = title;
        SubtitleText.Text = string.IsNullOrWhiteSpace(targetPath) ? string.Empty : targetPath;
        SubtitleText.ToolTip = targetPath;

        if (!string.IsNullOrWhiteSpace(targetPath) && (Directory.Exists(targetPath) || File.Exists(targetPath)))
        {
            OpenBtn.Content = selectFileInExplorer
                ? LocalizationManager.Get("ToastShowFile", "Show File")
                : LocalizationManager.Get("ToastOpenFolder", "Open Folder");
            OpenBtn.Visibility = Visibility.Visible;
        }
        else
        {
            OpenBtn.Visibility = Visibility.Collapsed;
        }

        _dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3500) };
        _dismissTimer.Tick += (_, _) => BeginClose();

        Loaded += (_, _) =>
        {
            PositionToast(anchorOwner);
            PlayEnterAnimation();
            _dismissTimer.Start();
        };

        Closed += (_, _) =>
        {
            _dismissTimer.Stop();
            _closedTcs.TrySetResult();
        };
    }

    public static void ShowToast(string title, string? targetPath, bool selectFileInExplorer = false, Window? anchorOwner = null)
    {
        var toast = new CompletionToastWindow(title, targetPath, selectFileInExplorer, anchorOwner);
        toast.Show();
    }

    public static Task ShowToastAndWaitAsync(string title, string? targetPath, bool selectFileInExplorer = false)
    {
        var toast = new CompletionToastWindow(title, targetPath, selectFileInExplorer, anchorOwner: null);
        toast.Show();
        return toast._closedTcs.Task;
    }

    private void PositionToast(Window? anchorOwner)
    {
        var workArea = SystemParameters.WorkArea;
        if (anchorOwner is { IsVisible: true, WindowState: not WindowState.Minimized })
        {
            Left = Math.Clamp(anchorOwner.Left + anchorOwner.ActualWidth - ActualWidth - 10, workArea.Left + 8, workArea.Right - ActualWidth - 8);
            Top = Math.Clamp(anchorOwner.Top + anchorOwner.ActualHeight - ActualHeight - 28, workArea.Top + 8, workArea.Bottom - ActualHeight - 8);
        }
        else
        {
            Left = workArea.Right - ActualWidth - 16;
            Top = workArea.Bottom - ActualHeight - 16;
        }
    }

    private void PlayEnterAnimation()
    {
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Card.BeginAnimation(OpacityProperty, fade);
        SlideTransform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slide);
    }

    private void BeginClose()
    {
        if (_closing) return;
        _closing = true;
        _dismissTimer.Stop();

        var fade = new DoubleAnimation(Card.Opacity, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => Close();
        Card.BeginAnimation(OpacityProperty, fade);
    }

    private void OnToastMouseEnter(object sender, MouseEventArgs e)
    {
        if (!_closing) _dismissTimer.Stop();
    }

    private void OnToastMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_closing) _dismissTimer.Start();
    }

    private void OnOpenTarget(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_targetPath))
            {
                if (_selectFileInExplorer && File.Exists(_targetPath))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_targetPath}\"") { UseShellExecute = true });
                else if (Directory.Exists(_targetPath))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_targetPath}\"") { UseShellExecute = true });
                else
                {
                    var parent = Path.GetDirectoryName(_targetPath);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{parent}\"") { UseShellExecute = true });
                }
            }
        }
        catch { }
        BeginClose();
    }

    private void OnDismiss(object sender, RoutedEventArgs e) => BeginClose();
}
