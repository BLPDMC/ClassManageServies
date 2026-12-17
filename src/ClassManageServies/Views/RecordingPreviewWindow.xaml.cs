using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassManageServies.Services;
using ClassManageServies.Views.Pages;

namespace ClassManageServies.Views;

/// <summary>
/// 自习录制最大化预览窗口：左侧大画面实时预览，右侧实时分贝（麦克风 RMS）、
/// 录制时长/分段信息。关闭预览不会停止录制；录制结束时自动关闭。
/// </summary>
public partial class RecordingPreviewWindow : Window
{
    private const int PreviewWidth = 1280;
    private const double LevelTrackWidth = 240;
    private const double MinDb = -60;
    private readonly AppHost _host;
    private readonly PreviewFrame _frame = new();
    private readonly AudioLevelService _audio = new();
    private readonly DispatcherTimer _frameTimer;
    private readonly DispatcherTimer _uiTimer;
    private WriteableBitmap? _bitmap;
    private bool _busy;
    private bool _closed;

    public RecordingPreviewWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();

        var fps = Math.Clamp(host.Config.Study.PreviewFps, 1, 30);
        _frameTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000.0 / fps)
        };
        _frameTimer.Tick += async (_, _) => await CaptureTickAsync();

        _uiTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
        _uiTimer.Tick += (_, _) => UiTick();

        Loaded += (_, _) =>
        {
            _audio.Start();
            _frameTimer.Start();
            _uiTimer.Start();
            Activate();
            Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _frameTimer.Stop();
            _uiTimer.Stop();
            try { _audio.Dispose(); } catch { }
        };
    }

    private async Task CaptureTickAsync()
    {
        if (_closed) return;
        if (!_host.Study.IsRecording) return;
        if (_busy) return;
        _busy = true;
        try
        {
            var ok = await Task.Run(() => _host.Study.CopyPreviewFrame(_frame));
            if (!ok || _closed) return;

            // WriteableBitmap 必须在 UI 线程写入
            if (_bitmap is null || _bitmap.PixelWidth != _frame.Width || _bitmap.PixelHeight != _frame.Height)
            {
                _bitmap = new WriteableBitmap(_frame.Width, _frame.Height, 96, 96, PixelFormats.Bgr24, null);
                PreviewImage.Source = _bitmap;
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, _frame.Width, _frame.Height), _frame.Buffer, _frame.Stride, 0);
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch
        {
            // 单帧失败跳过
        }
        finally
        {
            _busy = false;
        }
    }

    private void UiTick()
    {
        if (_closed) return;
        var current = _host.Study.Current;
        if (!_host.Study.IsRecording || current is null)
        {
            Close();
            return;
        }

        var elapsed = DateTime.Now - current.StartedAt;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var elapsedText = PageUtil.FormatDuration(elapsed);
        HeadElapsed.Text = elapsedText;
        InfoElapsed.Text = elapsedText;

        var segSec = current.SegmentSeconds > 0
            ? current.SegmentSeconds
            : Math.Clamp(_host.Config.Study.SegmentMinutes, 1, 120) * 60;
        var index = (int)(elapsed.TotalSeconds / segSec) + 1;
        var inSeg = TimeSpan.FromSeconds(elapsed.TotalSeconds % segSec);
        InfoSegment.Text = $"第 {index} 段";
        InfoProgress.Text = $"{PageUtil.FormatDuration(inSeg)} / {PageUtil.FormatDuration(TimeSpan.FromSeconds(segSec))}";
        InfoSegCount.Text = _host.Study.CurrentSegmentCount().ToString();

        var threshold = _host.Config.Study.AudioThresholdDb;
        DbThreshold.Text = $"阈值 {threshold:0.#} dB";

        // 阈值标记位置（-60~0dB 映射到 0~240px）
        var thresholdFrac = Fraction(Math.Clamp(threshold, MinDb, 0));
        ThresholdMark.Margin = new Thickness(thresholdFrac * (LevelTrackWidth - 2), 0, 0, 0);

        if (!_audio.IsRunning)
        {
            DbValue.Text = "—";
            DbStatus.Text = "麦克风不可用";
            DbStatus.Foreground = (Brush)FindResource("Brush.Amber");
            DbPeak.Text = _audio.Status;
            LevelFill.Width = 0;
            return;
        }

        var db = _audio.CurrentDb;
        var over = db > threshold;
        var frac = Fraction(db);
        LevelFill.Width = Math.Max(4, frac * LevelTrackWidth);
        LevelFill.Background = (Brush)FindResource(over ? "Brush.Red" : "Brush.Accent");

        DbValue.Text = db <= MinDb ? "<-60" : db.ToString("0.0");
        DbValue.Foreground = over ? (Brush)FindResource("Brush.Red") : Brushes.White;
        DbStatus.Text = over ? "超过阈值" : "正常";
        DbStatus.Foreground = over ? (Brush)FindResource("Brush.Red") : (Brush)FindResource("Brush.Green");

        var peak = _audio.PeakDb;
        DbPeak.Text = peak <= MinDb ? "峰值 — dB" : $"峰值 {peak:0.0} dB";
    }

    private static double Fraction(double db)
        => Math.Clamp((db - MinDb) / (0 - MinDb), 0, 1);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
