using System.Windows;
using System.Windows.Input;

namespace ClassManageServies.Views;

/// <summary>退出程序时的管理口令确认框。</summary>
public partial class ExitDialog : Window
{
    private readonly string _expected;

    public ExitDialog(string expectedPassword)
    {
        _expected = expectedPassword;
        InitializeComponent();
        OkBtn.Click += (_, _) => Confirm();
        CancelBtn.Click += (_, _) => DialogResult = false;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                Confirm();
                e.Handled = true;
            }
        };
        Loaded += (_, _) =>
        {
            Activate();
            PwdInput.Focus();
        };
    }

    private void Confirm()
    {
        if ((PwdInput.Password ?? "") == _expected)
        {
            DialogResult = true;
            return;
        }
        ErrorText.Visibility = Visibility.Visible;
        PwdInput.SelectAll();
        PwdInput.Focus();
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ErrorText.Visibility == Visibility.Visible)
            ErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { /* 忽略 */ }
        }
    }
}
