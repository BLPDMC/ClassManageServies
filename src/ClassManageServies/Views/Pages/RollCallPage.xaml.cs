using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassManageServies.Services;
using System.Windows.Threading;

namespace ClassManageServies.Views.Pages;

/// <summary>随机点名页：倒计时 3 秒 → 摄像头拍照 → 检测人物 → 随机抽取一位并放大其局部画面。</summary>
public partial class RollCallPage : UserControl, IPage
{
    private readonly AppHost _host;
    private readonly PreviewFrame _previewFrame = new();
    private WriteableBitmap? _previewBitmap;
    private CancellationTokenSource? _previewCts;
    private bool _busy;

    protected AppHost Host => _host;

    public RollCallPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
    }

    public void OnActivated()
    {
        // 保持上一次点名结果，不主动清空
    }

    public void OnTick()
    {
        // 点名由按钮触发，无需每秒刷新
    }

    private async void OnRollClick(object sender, RoutedEventArgs e) => await RunRollCallAsync();

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Host.OpenFolder(Host.Paths.RollCall);
    }

    private async Task RunRollCallAsync()
    {
        if (_busy) return;
        _busy = true;
        BtnRoll.IsEnabled = false;
        try
        {
            // 清空上一次结果
            PickedImage.Source = null;
            OriginalImage.Source = null;
            PickedPlaceholder.Visibility = Visibility.Collapsed;
            PickedSubPlaceholder.Visibility = Visibility.Collapsed;
            OriginalPlaceholder.Text = "正在拍照…";
            OriginalPlaceholder.Visibility = Visibility.Visible;
            PickedMeta.Text = "准备中";
            OriginalMeta.Text = "准备中";
            SetStatus("准备点名", "倒计时 3 秒，请同学们面向摄像头。", "Brush.Amber");

            // 倒计时 3 秒：期间实时显示摄像头预览
            _previewBitmap = null;
            var previewStarted = await Task.Run(() => Host.Camera.StartPreview());
            if (previewStarted)
            {
                _previewCts = new CancellationTokenSource();
                _ = PreviewLoopAsync(_previewCts.Token);
            }
            CountdownOverlay.Visibility = Visibility.Visible;
            for (var n = 3; n >= 1; n--)
            {
                CountdownText.Text = n.ToString();
                CountdownHint.Text = n == 1 ? "马上拍照…" : "请面向摄像头";
                await Task.Delay(1000);
            }
            // 关闭预览摄像头，随后用高分辨率重新抓拍
            try { _previewCts?.Cancel(); } catch { }
            _previewCts?.Dispose();
            _previewCts = null;
            Host.Camera.StopPreview();
            CountdownOverlay.Visibility = Visibility.Collapsed;

            PickedPlaceholder.Text = "正在拍照并识别画面中的人物…";
            PickedPlaceholder.Visibility = Visibility.Visible;
            PickedMeta.Text = "分析中";
            OriginalMeta.Text = "分析中";
            SetStatus("正在分析", "已拍照，正在识别画面中的人物并随机抽取…", "Brush.Accent");

            // 拍照 + 检测 + 随机抽取 + 裁剪局部图（后台线程，避免卡界面）
            var result = await Task.Run(() => Host.RollCall.CaptureAndPick());
            ShowResult(result);
        }
        catch (Exception ex)
        {
            CountdownOverlay.Visibility = Visibility.Collapsed;
            SetStatus("点名失败", ex.Message, "Brush.Red");
            Host.ShowToast("点名失败：" + ex.Message);
            BtnRollText.Text = "重新点名";
        }
        finally
        {
            try { _previewCts?.Cancel(); } catch { }
            _previewCts?.Dispose();
            _previewCts = null;
            try { Host.Camera.StopPreview(); } catch { }
            CountdownOverlay.Visibility = Visibility.Collapsed;
            _busy = false;
            BtnRoll.IsEnabled = true;
        }
    }

    private async Task PreviewLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var ok = await Task.Run(() => Host.Camera.ReadPreviewFrame(_previewFrame), token);
                if (ok && !token.IsCancellationRequested && IsVisible)
                {
                    if (_previewBitmap is null
                        || _previewBitmap.PixelWidth != _previewFrame.Width
                        || _previewBitmap.PixelHeight != _previewFrame.Height)
                    {
                        _previewBitmap = new WriteableBitmap(_previewFrame.Width, _previewFrame.Height,
                            96, 96, PixelFormats.Bgr24, null);
                        CountdownImage.Source = _previewBitmap;
                    }
                    _previewBitmap.WritePixels(
                        new Int32Rect(0, 0, _previewFrame.Width, _previewFrame.Height),
                        _previewFrame.Buffer, _previewFrame.Stride, 0);
                }
            }
            catch { /* 单帧失败跳过 */ }

            try { await Task.Delay(60, token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void ShowResult(RollCallResult r)
    {
        // 右侧现场照片（带选中框）
        var annotated = LoadImage(r.AnnotatedPath) ?? LoadImage(r.PhotoPath);
        if (annotated is not null)
        {
            OriginalImage.Source = annotated;
            OriginalPlaceholder.Visibility = Visibility.Collapsed;
        }
        else
        {
            OriginalImage.Source = null;
            OriginalPlaceholder.Text = "未获取到现场照片";
            OriginalPlaceholder.Visibility = Visibility.Visible;
        }

        var crop = LoadImage(r.CropPath);
        if (r.Ok && crop is not null)
        {
            PickedImage.Source = crop;
            PickedPlaceholder.Visibility = Visibility.Collapsed;
            PickedSubPlaceholder.Visibility = Visibility.Collapsed;
            PickedMeta.Text = $"第 {r.PickedIndex} / 共 {r.PersonCount} 人 · 置信度 {r.Confidence:0.00}";
            OriginalMeta.Text = $"{r.Time:HH:mm:ss} · 共 {r.PersonCount} 人";
            SetStatus("点名完成", $"已从 {r.PersonCount} 人中随机抽中第 {r.PickedIndex} 位，局部画面已放大显示。", "Brush.Green");
        }
        else
        {
            PickedImage.Source = null;
            PickedPlaceholder.Text = r.Ok ? "局部图加载失败，请重试" : r.Error;
            PickedPlaceholder.Visibility = Visibility.Visible;
            PickedSubPlaceholder.Text = "调整后点击「重新点名」再试一次";
            PickedSubPlaceholder.Visibility = Visibility.Visible;
            PickedMeta.Text = "未抽中";
            OriginalMeta.Text = r.PersonCount > 0 ? $"{r.Time:HH:mm:ss} · 共 {r.PersonCount} 人" : $"{r.Time:HH:mm:ss}";
            var error = string.IsNullOrWhiteSpace(r.Error) ? "未能抽取到人物，请重试" : r.Error;
            SetStatus("未完成点名", error, "Brush.Red");
            Host.ShowToast(error);
        }
        BtnRollText.Text = "重新点名";
    }

    private void SetStatus(string title, string description, string brushKey)
    {
        RollTitle.Text = title;
        RollDesc.Text = description;
        try { StatusDot.Fill = (Brush)FindResource(brushKey); } catch { /* 忽略 */ }
    }

    private static BitmapImage? LoadImage(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path, UriKind.Absolute);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }
}
