using System.Windows;
using System.Windows.Input;

namespace ClassManageServies.Views;

/// <summary>口令输入对话框（自习课录制开启/停止）。</summary>
public partial class PasswordDialog : Window
{
    public string Password { get; private set; } = "";

    public PasswordDialog(string title, string description)
    {
        InitializeComponent();
        TitleText.Text = title;
        DescText.Text = description;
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
        var pwd = PwdInput.Password ?? "";
        if (pwd.Length == 0)
        {
            ErrorText.Text = "请输入口令";
            ErrorText.Visibility = Visibility.Visible;
            PwdInput.Focus();
            return;
        }
        Password = pwd;
        DialogResult = true;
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
