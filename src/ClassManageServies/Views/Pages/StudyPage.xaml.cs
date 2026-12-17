using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassManageServies.Models;
using ClassManageServies.Services;
using ClassManageServies.ViewModels;

namespace ClassManageServies.Views.Pages;

public partial class StudyPage : UserControl, IPage
{
    private const int PreviewWidth = 640;
    private readonly ObservableCollection<SessionRow> _sessions = new();
    private readonly DispatcherTimer _previewTimer;
    private readonly PreviewFrame _previewFrame = new();
    private WriteableBitmap? _previewBitmap;
    private bool _previewBusy;
    private string _sessionSignature = "";
    private bool _recordingUi;

    protected AppHost Host { get; }
    private MainWindow? Shell => Window.GetWindow(this) as MainWindow;
    private void Toast(string message) => Host.ShowToast(message);
    private int PreviewFps => Math.Clamp(Host.Config.Study.PreviewFps, 1, 30);

    public StudyPage(AppHost host)
    {
        Host = host;
        InitializeComponent();
        SessionList.ItemsSource = _sessions;

        var study = host.Config.Study;
        var minutes = Math.Clamp(study.SegmentMinutes, 1, 120);
        PageDesc.Text = $"摄像头画面与麦克风同步录制，按 {minutes} 分钟分段存储，停止后自动拼接为单个视频并提取音轨。";
        ParamSegment.Text = $"{minutes} 分钟";
        ParamThreshold.Text = $"{study.AudioThresholdDb:0.#} dB";
        LiveThreshold.Text = $"{study.AudioThresholdDb:0.#} dB";
        ParamSegments.Text = "0";
        PersonToggle.IsChecked = study.PersonAnalysis;
        UpdatePersonStatus();

        // 预览帧率来自配置（1~30），仅影响监看画面，不影响录制帧率；设置页修改后下次开始录制生效
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000.0 / PreviewFps)
        };
        _previewTimer.Tick += async (_, _) => await PreviewTickAsync();
    }

    public void OnActivated()
    {
        UpdateRecordingUi(resetPreview: false);
        RefreshSessions(force: true);
        OnTick();
    }

    public void OnTick()
    {
        if (!IsVisible) return;
        if (Host.Study.IsRecording)
        {
            UpdateLiveStatus();
        }
        UpdatePersonStatus();
        RefreshSessions(force: false);
    }

    private void UpdatePersonStatus()
    {
        PersonStatus.Text = Host.Person.Status;
    }

    private void OnPersonToggleClick(object sender, RoutedEventArgs e)
    {
        var on = PersonToggle.IsChecked == true;
        Host.Config.Study.PersonAnalysis = on;
        Host.SaveConfig();
        UpdatePersonStatus();
        Toast(on
            ? "人物分析已开启：录制中低频采样检测人物身体，空闲时分析摄像头照片（开销小）"
            : "人物分析已关闭");
    }

    // ---------- 录制状态 ----------

    private void UpdateRecordingUi(bool resetPreview)
    {
        var recording = Host.Study.IsRecording;
        _recordingUi = recording;

        RecDot.Fill = (Brush)FindResource(recording ? "Brush.Red" : "Brush.Ink3");
        RecordTitle.Text = recording ? "正在录制" : "未在录制";
        RecordTitle.Foreground = (Brush)FindResource(recording ? "Brush.Red" : "Brush.Ink");

        if (recording)
        {
            var current = Host.Study.Current;
            var segMin = current is { SegmentSeconds: > 0 }
                ? Math.Max(1, current.SegmentSeconds / 60)
                : Math.Clamp(Host.Config.Study.SegmentMinutes, 1, 120);
            RecordDesc.Text = $"摄像头与麦克风录制中 · 每 {segMin} 分钟分段 · 停止需输入口令";
            BtnStart.Visibility = Visibility.Collapsed;
            BtnStop.Visibility = Visibility.Visible;
            BtnStop.IsEnabled = true;
            LiveBadge.Visibility = Visibility.Visible;
            BtnMagnify.Visibility = Visibility.Visible;
            PreviewMeta.Text = $"摄像头预览 · {PreviewFps} 帧/秒";
            _previewTimer.Interval = TimeSpan.FromMilliseconds(1000.0 / PreviewFps);
            RecordElapsed.Text = "00:00:00";
            LiveElapsed.Text = "00:00:00";
            LiveSegment.Text = "第 1 段";
            LiveProgress.Text = $"00:00 / {PageUtil.FormatDuration(TimeSpan.FromSeconds(segMin * 60))}";
            LiveSegCount.Text = "0";
            if (resetPreview)
            {
                // 重新开始时按当前分辨率重建，避免中途改分辨率后尺寸不匹配
                _previewBitmap = null;
                PreviewImage.Source = null;
                PreviewPlaceholder.Text = "正在等待首帧画面…";
                PreviewPlaceholder.Visibility = Visibility.Visible;
            }
            if (!_previewTimer.IsEnabled) _previewTimer.Start();
        }
        else
        {
            RecordDesc.Text = "开启与关闭均需输入口令，口令不会明文保存。";
            BtnStart.Visibility = Visibility.Visible;
            BtnStart.IsEnabled = true;
            BtnStop.Visibility = Visibility.Collapsed;
            PreviewMeta.Text = "等待录制";
            LiveBadge.Visibility = Visibility.Collapsed;
            BtnMagnify.Visibility = Visibility.Collapsed;
            LiveSegment.Text = "—";
            LiveProgress.Text = "—";
            LiveElapsed.Text = "00:00:00";
            RecordElapsed.Text = "00:00:00";
            if (_previewTimer.IsEnabled) _previewTimer.Stop();
            _previewBitmap = null;
            PreviewImage.Source = null;
            PreviewPlaceholder.Text = "开始录制后在此显示摄像头画面";
            PreviewPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void UpdateLiveStatus()
    {
        var current = Host.Study.Current;
        if (current is null || !current.IsRecording) return;

        var elapsed = DateTime.Now - current.StartedAt;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var elapsedText = PageUtil.FormatDuration(elapsed);
        RecordElapsed.Text = elapsedText;
        LiveElapsed.Text = elapsedText;

        var segSec = current.SegmentSeconds > 0
            ? current.SegmentSeconds
            : Math.Clamp(Host.Config.Study.SegmentMinutes, 1, 120) * 60;
        var index = (int)(elapsed.TotalSeconds / segSec) + 1;
        var inSeg = TimeSpan.FromSeconds(elapsed.TotalSeconds % segSec);
        LiveSegment.Text = $"第 {index} 段";
        LiveProgress.Text = $"{PageUtil.FormatDuration(inSeg)} / {PageUtil.FormatDuration(TimeSpan.FromSeconds(segSec))}";

        var count = Host.Study.CurrentSegmentCount();
        LiveSegCount.Text = count.ToString();
        ParamSegments.Text = count.ToString();
    }

    private async Task PreviewTickAsync()
    {
        if (!Host.Study.IsRecording)
        {
            _previewTimer.Stop();
            return;
        }
        // 页面不可见（切到其他页或窗口隐藏到托盘）时不做预览抓取，避免无谓开销
        if (!IsVisible) return;
        UpdateLiveStatus();
        // 最大化预览窗口打开时由它负责抓帧，主界面预览暂停
        if (Host.IsRecordingPreviewOpen) return;
        if (_previewBusy) return;
        _previewBusy = true;
        try
        {
            // 后台线程只负责从录制服务复制最新摄像头帧到复用字节缓冲，不碰 WPF 对象
            var ok = await Task.Run(() => Host.Study.CopyPreviewFrame(_previewFrame));
            if (!ok || !Host.Study.IsRecording) return;

            // 关键修复：WriteableBitmap 有线程亲和性，必须在 UI 线程（await 回来之后）写入像素，
            // 之前在 Task.Run 里直接 WritePixels 会抛异常被吞掉，导致预览一直加载不出来
            if (_previewBitmap is null
                || _previewBitmap.PixelWidth != _previewFrame.Width
                || _previewBitmap.PixelHeight != _previewFrame.Height)
            {
                _previewBitmap = new WriteableBitmap(_previewFrame.Width, _previewFrame.Height, 96, 96, PixelFormats.Bgr24, null);
                PreviewImage.Source = _previewBitmap;
            }
            _previewBitmap.WritePixels(
                new Int32Rect(0, 0, _previewFrame.Width, _previewFrame.Height),
                _previewFrame.Buffer, _previewFrame.Stride, 0);
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch
        {
            // 单帧失败跳过，下一拍继续
        }
        finally
        {
            _previewBusy = false;
        }
    }

    private void OnMagnifyClick(object sender, RoutedEventArgs e) => Host.OpenRecordingPreview();

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        var min = Math.Max(4, Host.Config.Study.PasswordMinLength);
        var dlg = new PasswordDialog("开启自习课监控",
            $"请设置本次录制的临时口令（至少 {min} 位，最多 64 位）。停止录制时需要再次输入，口令不会明文保存。");
        var owner = Window.GetWindow(this);
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (dlg.ShowDialog() != true) return;

        BtnStart.IsEnabled = false;
        var password = dlg.Password;
        var result = await Task.Run(() => Host.Study.Start(password));
        BtnStart.IsEnabled = true;

        if (result.ok)
        {
            UpdateRecordingUi(resetPreview: true);
            UpdateLiveStatus();
            RefreshSessions(force: true);
            Toast(result.msg);
            Shell?.RefreshChrome();
        }
        else
        {
            Toast(result.msg);
        }
    }

    private async void OnStopClick(object sender, RoutedEventArgs e)
    {
        var dlg = new PasswordDialog("停止录制", "请输入开启录制时设置的临时口令。");
        var owner = Window.GetWindow(this);
        if (owner is { IsVisible: true }) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (dlg.ShowDialog() != true) return;

        BtnStop.IsEnabled = false;
        var password = dlg.Password;
        var result = await Task.Run(() => Host.Study.Stop(password));
        BtnStop.IsEnabled = true;

        if (result.ok)
        {
            UpdateRecordingUi(resetPreview: true);
            RefreshSessions(force: true);
            Toast(result.msg);
            Shell?.RefreshChrome();
        }
        else
        {
            Toast(result.msg);
        }
    }

    // ---------- 录制记录表 ----------

    private void RefreshSessions(bool force)
    {
        var sessions = Host.Study.GetSessions();
        var now = DateTime.Now;

        // 先计算签名，数据未变化时不重建列表，避免滚动位置和选中项跳动
        var sigBuilder = new System.Text.StringBuilder();
        foreach (var s in sessions)
        {
            sigBuilder.Append(s.Id).Append('|').Append(s.State).Append('|').Append(s.SegmentCount)
                .Append('|').Append(s.AudioExceedCount).Append('|').Append(s.OutputFile).Append('|').Append(s.Error);
            if (s.State == StudyState.Recording)
                sigBuilder.Append('|').Append((int)(now - s.StartedAt).TotalSeconds);
            sigBuilder.Append(';');
        }
        var signature = sigBuilder.ToString();
        if (!force && signature == _sessionSignature) return;
        _sessionSignature = signature;

        _sessions.Clear();
        for (var i = sessions.Count - 1; i >= 0; i--)
            _sessions.Add(ToRow(sessions[i], now));

        SessionEmpty.Visibility = _sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private SessionRow ToRow(StudySession s, DateTime now)
    {
        var (stateText, stateBrush) = s.State switch
        {
            StudyState.Recording => ("录制中", UiBrush.Red),
            StudyState.Finalizing => ("处理中", UiBrush.Amber),
            StudyState.Completed => ("已完成", UiBrush.Green),
            StudyState.Failed => ("失败", UiBrush.Red),
            StudyState.Interrupted => ("已中断", UiBrush.Amber),
            _ => (s.State, UiBrush.Ink3)
        };

        TimeSpan? duration = null;
        if (s.State == StudyState.Recording) duration = now - s.StartedAt;
        else if (s.StoppedAt is not null) duration = s.StoppedAt.Value - s.StartedAt;
        else if (s.AudioDurationSeconds > 0) duration = TimeSpan.FromSeconds(s.AudioDurationSeconds);
        var durationText = duration is null ? "—" : PageUtil.FormatDuration(duration.Value);

        string exceedText;
        Brush exceedBrush = UiBrush.Ink3;
        if (s.State == StudyState.Completed)
        {
            if (s.AudioExceedCount > 0)
            {
                exceedText = s.AudioPeakDb is not null
                    ? $"{s.AudioExceedCount} 次 · 峰值 {s.AudioPeakDb:0.0} dB"
                    : $"{s.AudioExceedCount} 次";
                exceedBrush = UiBrush.Red;
            }
            else
            {
                exceedText = s.AudioPeakDb is not null ? "0 次" : "—";
            }
        }
        else
        {
            exceedText = "—";
        }

        var fileText = "—";
        if (!string.IsNullOrEmpty(s.OutputFile)) fileText = Path.GetFileName(s.OutputFile);
        else if (!string.IsNullOrEmpty(s.AudioFile)) fileText = Path.GetFileName(s.AudioFile);
        else if (!string.IsNullOrEmpty(s.Error)) fileText = "失败";

        var tips = new List<string>();
        if (!string.IsNullOrEmpty(s.OutputFile)) tips.Add("视频：" + s.OutputFile);
        if (!string.IsNullOrEmpty(s.AudioFile)) tips.Add("音轨：" + s.AudioFile);
        if (!string.IsNullOrEmpty(s.Error)) tips.Add("说明：" + s.Error);
        if (s.State == StudyState.Completed && s.AudioThresholdDb != 0)
            tips.Add($"音量：阈值 {s.AudioThresholdDb:0.#} dB，平均 {(s.AudioAvgDb is null ? "—" : s.AudioAvgDb.Value.ToString("0.0") + " dB")}");

        var canOpen = Host.Study.TryGetSessionFolder(s.Id, out _);

        return new SessionRow
        {
            SessionId = s.Id,
            StartText = s.StartedAt.ToString("MM-dd HH:mm:ss"),
            DurationText = durationText,
            StateText = stateText,
            StateBrush = stateBrush,
            SegmentsText = s.SegmentCount.ToString(),
            ExceedText = exceedText,
            ExceedBrush = exceedBrush,
            FileText = fileText,
            ToolTipText = string.Join("\n", tips),
            CanOpen = canOpen
        };
    }

    private void OnRefreshSessionsClick(object sender, RoutedEventArgs e)
    {
        RefreshSessions(force: true);
        Toast("已刷新");
    }

    private void OnOpenSessionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SessionRow row })
        {
            if (Host.Study.TryGetSessionFolder(row.SessionId, out var folder))
                Host.OpenFolder(folder);
            else
                Toast("录制目录不存在");
        }
    }
}
