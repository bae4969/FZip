using System.Windows;
using FZip.App.Services;
using FZip.Core.Models;

namespace FZip.App.Views;

public partial class ProgressWindow : Window
{
    private readonly CancellationTokenSource _cts = new();
    public CancellationToken CancellationToken => _cts.Token;

    public ProgressWindow(string operationTitle)
    {
        InitializeComponent();
        ThemeManager.ApplyWindowTitleBar(this);
        Title = $"FZip — {operationTitle}";
        TitleText.Text = operationTitle;
        Closing += (_, _) => _cts.Cancel();
    }

    public IProgress<ProgressReport> CreateProgress() => new Progress<ProgressReport>(report =>
    {
        Bar.Value = Math.Clamp(report.Percent, 0, 100);
        PercentText.Text = $"{report.Percent:0}%";
        if (!string.IsNullOrEmpty(report.CurrentItem))
            ItemText.Text = report.CurrentItem;
    });

    public Task<ConflictDecision> AskConflictOnUiThreadAsync(FileConflictInfo info)
    {
        return Dispatcher.InvokeAsync(() =>
        {
            var dlg = new ConflictDialog(info) { Owner = this };
            dlg.ShowDialog();
            return dlg.Decision;
        }).Task;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        CancelBtn.IsEnabled = false;
        _cts.Cancel();
    }
}
