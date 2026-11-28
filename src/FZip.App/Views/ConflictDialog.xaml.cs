using System.Windows;
using FZip.App.Services;
using FZip.Core.Models;

namespace FZip.App.Views;

public partial class ConflictDialog : Window
{
    public ConflictDecision Decision { get; private set; } = new(ConflictAction.Cancel, false);

    public ConflictDialog(FileConflictInfo info)
    {
        InitializeComponent();
        ThemeManager.ApplyWindowTitleBar(this);

        PathText.Text = info.RelativePath;
        ExistingSizeText.Text = FormatHelper.FormatBytes(info.ExistingSize);
        ExistingDateText.Text = info.ExistingModified.ToString("yyyy-MM-dd HH:mm:ss");
        IncomingSizeText.Text = FormatHelper.FormatBytes(info.IncomingSize);
        IncomingDateText.Text = info.IncomingModified.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private void Finish(ConflictAction action)
    {
        Decision = new ConflictDecision(action, ApplyAllCheck.IsChecked == true);
        DialogResult = action != ConflictAction.Cancel;
        Close();
    }

    private void OnOverwrite(object sender, RoutedEventArgs e) => Finish(ConflictAction.Overwrite);
    private void OnRename(object sender, RoutedEventArgs e) => Finish(ConflictAction.Rename);
    private void OnSkip(object sender, RoutedEventArgs e) => Finish(ConflictAction.Skip);
    private void OnCancel(object sender, RoutedEventArgs e) => Finish(ConflictAction.Cancel);
}
