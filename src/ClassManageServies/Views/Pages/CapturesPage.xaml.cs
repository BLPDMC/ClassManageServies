using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClassManageServies.Models;
using ClassManageServies.ViewModels;

namespace ClassManageServies.Views.Pages;

public partial class CapturesPage : UserControl, IPage
{
    private const int ShowCap = 500;
    private readonly ObservableCollection<CaptureRow> _rows = new();
    private readonly object _pendingLock = new();
    private readonly Queue<CaptureRecord> _pending = new();
    private readonly HashSet<string> _seenIds = new();

    protected AppHost Host { get; }
    private MainWindow? Shell => Window.GetWindow(this) as MainWindow;
    private void Toast(string message) => Host.ShowToast(message);

    public CapturesPage(AppHost host)
    {
        Host = host;
        InitializeComponent();
        CapturesList.ItemsSource = _rows;
        Host.Capture.Captured += rec =>
        {
            lock (_pendingLock) _pending.Enqueue(rec);
        };
        PageDesc.Text = $"每 {Math.Max(1, host.Config.Capture.IntervalMinutes)} 分钟与前台界面变化时的屏幕截图和摄像头照片。";
    }

    public void OnActivated()
    {
        LoadRecent();
        OnTick();
    }

    public void OnTick()
    {
        if (!IsVisible) return;

        var changed = false;
        lock (_pendingLock)
        {
            while (_pending.Count > 0)
            {
                var rec = _pending.Dequeue();
                if (!_seenIds.Add(rec.Id)) continue;
                _rows.Insert(0, ToRow(rec));
                changed = true;
            }
        }
        if (changed)
        {
            while (_rows.Count > ShowCap) _rows.RemoveAt(_rows.Count - 1);
            if (_seenIds.Count > 4000)
            {
                _seenIds.Clear();
                foreach (var r in _rows) _seenIds.Add(r.Id);
            }
            CapturesEmpty.Visibility = Visibility.Collapsed;
        }
        CapturesMeta.Text = $"累计 {Host.Capture.TotalCaptures} 条 · 双击可定位文件";
    }

    private void LoadRecent()
    {
        lock (_pendingLock) _pending.Clear();
        _rows.Clear();
        _seenIds.Clear();
        var recent = Host.Capture.GetRecent(ShowCap);
        foreach (var rec in recent)
        {
            if (!_seenIds.Add(rec.Id)) continue;
            _rows.Add(ToRow(rec));
        }
        CapturesEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private CaptureRow ToRow(CaptureRecord rec)
    {
        var screenFull = ToFullPath(rec.ScreenImage);
        var cameraFull = ToFullPath(rec.CameraImage);
        var trigger = rec.Trigger switch
        {
            CaptureTrigger.Timer => "定时",
            CaptureTrigger.ForegroundChange => "界面变化",
            CaptureTrigger.Manual => "手动",
            _ => "未知"
        };
        var tips = new List<string> { rec.Timestamp.ToString("yyyy-MM-dd HH:mm:ss") };
        if (!string.IsNullOrEmpty(rec.ForegroundTitle)) tips.Add("前台窗口：" + rec.ForegroundTitle);
        if (screenFull.Length > 0) tips.Add("屏幕：" + screenFull);
        if (cameraFull.Length > 0) tips.Add("摄像头：" + cameraFull);
        tips.Add("双击可在资源管理器中定位文件");

        return new CaptureRow
        {
            Id = rec.Id,
            TimeText = rec.Timestamp.ToString("MM-dd HH:mm:ss"),
            TriggerText = trigger,
            TitleText = string.IsNullOrWhiteSpace(rec.ForegroundTitle) ? "—" : rec.ForegroundTitle!,
            ScreenText = screenFull.Length > 0 ? Path.GetFileName(screenFull) : "—",
            CameraText = cameraFull.Length > 0 ? Path.GetFileName(cameraFull) : "—",
            ToolTipText = string.Join("\n", tips),
            ScreenFullPath = screenFull,
            CameraFullPath = cameraFull
        };
    }

    private string ToFullPath(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return "";
        try
        {
            return Host.Paths.ResolveRelative(relative);
        }
        catch { return ""; }
    }

    private async void OnCaptureNowClick(object sender, RoutedEventArgs e)
    {
        BtnCaptureNow.IsEnabled = false;
        try
        {
            var rec = await Task.Run(() => Host.Capture.CaptureByTrigger(CaptureTrigger.Manual));
            if (rec is null)
            {
                Toast("抓拍失败，请稍后重试");
            }
            else
            {
                if (_seenIds.Add(rec.Id))
                {
                    _rows.Insert(0, ToRow(rec));
                    while (_rows.Count > ShowCap) _rows.RemoveAt(_rows.Count - 1);
                    CapturesEmpty.Visibility = Visibility.Collapsed;
                }
                Toast("抓拍完成");
            }
        }
        catch (Exception ex)
        {
            Toast("抓拍失败：" + ex.Message);
        }
        finally
        {
            BtnCaptureNow.IsEnabled = true;
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        LoadRecent();
        OnTick();
        Toast("已刷新");
    }

    private void OnCaptureDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CapturesList.SelectedItem is not CaptureRow row) return;
        var path = row.ScreenFullPath.Length > 0 ? row.ScreenFullPath : row.CameraFullPath;
        if (path.Length == 0)
        {
            Toast("该记录没有可打开的文件");
            return;
        }
        Host.RevealFile(path);
    }
}
