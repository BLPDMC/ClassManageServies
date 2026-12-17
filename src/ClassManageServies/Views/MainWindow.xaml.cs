using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassManageServies.Native;
using ClassManageServies.Views.Pages;

namespace ClassManageServies.Views;

public partial class MainWindow : Window
{
    private readonly AppHost _host;
    private readonly OverviewPage _overviewPage;
    private readonly StudyPage _studyPage;
    private readonly RollCallPage _rollCallPage;
    private readonly ProcessPage _processPage;
    private readonly CapturesPage _capturesPage;
    private readonly DataPage _dataPage;
    private readonly SettingsPage _settingsPage;
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _toastTimer;
    private UserControl? _activePage;
    private bool _navigating;

    public MainWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        ApplyWindowIcon();
        SourceInitialized += (_, _) =>
        {
            DwmInterop.ApplyWindowChrome(this);
            WindowMaximizeFix.Attach(this);
        };

        _overviewPage = new OverviewPage(host);
        _studyPage = new StudyPage(host);
        _rollCallPage = new RollCallPage(host);
        _processPage = new ProcessPage(host);
        _capturesPage = new CapturesPage(host);
        _dataPage = new DataPage(host);
        _settingsPage = new SettingsPage(host);
        foreach (var page in new UserControl[] { _overviewPage, _studyPage, _rollCallPage, _processPage, _capturesPage, _dataPage, _settingsPage })
        {
            page.Visibility = Visibility.Collapsed;
            PageHost.Children.Add(page);
        }
        _overviewPage.Visibility = Visibility.Visible;
        _activePage = _overviewPage;

        _tickTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _tickTimer.Tick += (_, _) => Tick();
        _tickTimer.Start();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastHost.Visibility = Visibility.Collapsed;
        };

        Loaded += (_, _) =>
        {
            RefreshChrome();
            (_activePage as IPage)?.OnActivated();
        };
    }

    private void ApplyWindowIcon()
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Resources", "app.ico");
            if (File.Exists(iconPath))
                Icon = BitmapFrame.Create(new Uri(iconPath, UriKind.Absolute));
        }
        catch { /* 图标缺失不影响运行 */ }
    }

    /// <summary>切换页面（供侧栏与页面内跳转使用）。</summary>
    public void Navigate(string pageKey)
    {
        if (_navigating) return;
        _navigating = true;
        try
        {
            var buttons = FindNavButtons();
            foreach (var rb in buttons)
            {
                if ((string?)rb.Tag == pageKey)
                {
                    rb.IsChecked = true;
                    break;
                }
            }
        }
        finally
        {
            _navigating = false;
        }
        ShowPage(pageKey);
    }

    private IEnumerable<RadioButton> FindNavButtons()
    {
        return FindVisualChildren<RadioButton>(this);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T matched) yield return matched;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (_navigating) return;
        if (sender is RadioButton { Tag: string key } && PageHost is not null)
            ShowPage(key);
    }

    private void ShowPage(string key)
    {
        UserControl? target = key switch
        {
            "overview" => _overviewPage,
            "study" => _studyPage,
            "rollcall" => _rollCallPage,
            "process" => _processPage,
            "captures" => _capturesPage,
            "data" => _dataPage,
            "settings" => _settingsPage,
            _ => null
        };
        if (target is null || ReferenceEquals(target, _activePage)) return;

        if (_activePage is not null) _activePage.Visibility = Visibility.Collapsed;
        _activePage = target;
        target.Visibility = Visibility.Visible;
        // 轻微淡入，切换更自然（原生渲染，开销可忽略）
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
        (target as IPage)?.OnActivated();
    }

    private void Tick()
    {
        RefreshChrome();
        (_activePage as IPage)?.OnTick();
    }

    /// <summary>刷新侧栏/顶栏的全局状态。</summary>
    public void RefreshChrome()
    {
        var recording = _host.Study.IsRecording;
        SideDot.Fill = (Brush)FindResource(recording ? "Brush.Red" : "Brush.Green");
        SideStatus.Text = recording ? "正在录制自习课" : "后台运行中";
        TopMeta.Text = recording ? "自习录制中 · 后台运行中" : "后台运行中 · 本地数据";
        NavStudyTag.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        NavEventTag.Text = _host.Timeline.TotalEvents.ToString();
        NavCapTag.Text = _host.Capture.TotalCaptures.ToString();
    }

    /// <summary>显示一条轻提示（约 2.6 秒自动消失）。</summary>
    public void ShowToastMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        ToastText.Text = message;
        ToastHost.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { /* 忽略 */ }
        }
    }

    private void OnMinClick(object sender, RoutedEventArgs e) => _host.HideMainWindow();

    private void OnCloseClick(object sender, RoutedEventArgs e) => _host.HideMainWindow();

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        ShowToastMessage("正在打包归档…");
        try
        {
            var path = await Task.Run(() => _host.Export.Export());
            ShowToastMessage("导出完成");
            _host.RevealFile(path);
        }
        catch (Exception ex)
        {
            ShowToastMessage("导出失败：" + ex.Message);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_host.IsExiting)
        {
            // 关闭按钮只隐藏到托盘，后台服务继续运行
            e.Cancel = true;
            Hide();
            return;
        }
        _tickTimer.Stop();
        _toastTimer.Stop();
        base.OnClosing(e);
    }
}
