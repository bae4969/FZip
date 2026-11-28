using System.Windows;
using System.Windows.Input;
using FZip.App.Services;

namespace FZip.App.Views;

public partial class PasswordDialog : Window
{
    public string EnteredPassword => PwdBox.Password;

    public PasswordDialog()
    {
        InitializeComponent();
        ThemeManager.ApplyWindowTitleBar(this);
        Loaded += (_, _) => PwdBox.Focus();
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            OnOk(sender, e);
        else if (e.Key == Key.Escape)
            OnCancel(sender, e);
    }
}
