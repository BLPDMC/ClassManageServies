using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ClassManageServies.Native;
using ClassManageServies.Services;

namespace ClassManageServies.Views;

/// <summary>
/// U 盘插入提示窗：显示在屏幕右下角（任务栏上方），强制定在最顶层。
/// 普通 Topmost 会被后出现的置顶窗口（如希沃管家弹窗）压下去，
/// 因此这里除了 Topmost 外还每 80ms 调用一次 SetWindowPos(HWND_TOPMOST) 重新声明置顶，
/// 并把窗口设为工具窗口（不出现在任务栏/Alt+Tab），不会抢走当前焦点。
/// </summary>
public partial class UsbToastWindow : Window
{
    private const int AutoCloseSeconds = 30;
    private const int TopmostIntervalMs = 80;

    private readonly AppHost _host;
    private readonly DispatcherTimer _topmostTimer;
    private readonly DispatcherTimer _closeTimer;
    private UsbDriveInfo? _drive;
    private int _remainingSeconds = AutoCloseSeconds;
    private IntPtr _hwnd;

    public UsbToastWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();

        _topmostTimer = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromMilliseconds(TopmostIntervalMs)
        };
        _topmostTimer.Tick += (_, _) => Win32Api.ForceTopmost(_hwnd);

        _closeTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _closeTimer.Tick += (_, _) => OnCloseTick();

        SourceInitialized += (_, _) =>
        {
            try
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Win32Api.MakeToolWindow(_hwnd);
                Win32Api.ForceTopmost(_hwnd);
            }
            catch { /* 忽略 */ }
        };

        Loaded += (_, _) =>
        {
            PositionBottomRight();
            Win32Api.ForceTopmost(_hwnd);
            _topmostTimer.Start();
        };

        SizeChanged += (_, _) => PositionBottomRight();

        // 鼠标停留时暂停倒计时，移开后继续
        MouseEnter += (_, _) => _closeTimer.Stop();
        MouseLeave += (_, _) => _closeTimer.Start();

        // 失活时立刻重新置顶（被其他置顶窗口抢到上面时尽快抢回）
        Deactivated += (_, _) => Win32Api.ForceTopmost(_hwnd);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };

        Closed += (_, _) =>
        {
            _topmostTimer.Stop();
            _closeTimer.Stop();
        };

        OpenBtn.Click += OnOpenClick;
        CloseBtn.Click += OnCloseClick;
        CloseIconBtn.Click += OnCloseClick;
    }

    /// <summary>显示（或更新为）指定 U 盘的信息并重置倒计时。</summary>
    public void ShowDrive(UsbDriveInfo drive)
    {
        _drive = drive;
        DriveNameText.Text = drive.DisplayName;
        var meta = "可移动磁盘";
        if (drive.TotalBytes > 0 && drive.FreeBytes > 0)
            meta += $" · 可用 {UsbDriveInfo.FormatSize(drive.FreeBytes)}";
        meta += " · 点击「打开 U 盘」在资源管理器中查看";
        DriveMetaText.Text = meta;
        InsertTimeText.Text = $"插入时间 {DateTime.Now:HH:mm:ss}";

        _remainingSeconds = AutoCloseSeconds;
        AutoCloseText.Text = $"{_remainingSeconds} 秒后自动关闭";
        _closeTimer.Stop();
        _closeTimer.Start();

        if (IsLoaded)
        {
            UpdateLayout();
            PositionBottomRight();
            Win32Api.ForceTopmost(_hwnd);
        }
    }

    private void OnCloseTick()
    {
        if (_remainingSeconds > 0) _remainingSeconds--;
        AutoCloseText.Text = $"{_remainingSeconds} 秒后自动关闭";
        if (_remainingSeconds <= 0) Close();
    }

    /// <summary>贴到主屏工作区右下角（避开任务栏），如有多屏取当前鼠标所在屏的工作区也可，这里用主屏工作区。</summary>
    private void PositionBottomRight()
    {
        if (!IsLoaded) return;
        try
        {
            var wa = SystemParameters.WorkArea;
            Left = Math.Max(wa.Left, wa.Right - ActualWidth - 8);
            Top = Math.Max(wa.Top, wa.Bottom - ActualHeight - 8);
        }
        catch { /* 忽略 */ }
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var root = _drive?.Root;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            _host.ShowToast("U 盘已移除或无法访问");
            Close();
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _host.ShowToast("打开 U 盘失败：" + ex.Message);
        }
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
