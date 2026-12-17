using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;
using ClassManageServies.Native;

namespace ClassManageServies.Services;

/// <summary>
/// 截屏服务：
/// - 定时抓拍（默认每 5 分钟）；
/// - 前台窗口切换/界面变化时抓拍（带去抖与最小间隔节流）；
/// - 每次抓拍同时用摄像头拍一张照片。
/// 全程后台线程执行，UI 线程零阻塞；图片按日期分目录存储。
/// </summary>
public sealed class CaptureService : IDisposable
{
    private sealed record ForegroundKey(IntPtr Handle, string Title, string Process);

    private readonly AppConfig _config;
    private readonly AppPaths _paths;
    private readonly CameraService _camera;
    private readonly object _lock = new();
    private readonly List<CaptureRecord> _index = new();

    private System.Threading.Timer? _timer;
    private CancellationTokenSource? _cts;
    private ForegroundKey? _lastForeground;
    private DateTime _lastCaptureAt = DateTime.MinValue;
    private int _totalCaptures;

    public event Action<CaptureRecord>? Captured;
    public int TotalCaptures => Volatile.Read(ref _totalCaptures);
    public DateTime LastCaptureAt => _lastCaptureAt;

    public CaptureService(AppConfig config, AppPaths paths, CameraService camera)
    {
        _config = config;
        _paths = paths;
        _camera = camera;

        var idx = JsonStore.Load(_paths.CapturesIndex, () => new List<CaptureRecord>());
        _index.AddRange(idx);
        _totalCaptures = _index.Count;
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();

        // 定时抓拍：System.Threading.Timer，不占用 UI 线程
        var interval = Math.Max(1, _config.Capture.IntervalMinutes) * 60_000;
        _timer = new System.Threading.Timer(_ => CaptureByTrigger(CaptureTrigger.Timer), null, interval, interval);

        if (_config.Capture.CaptureOnForegroundChange)
            _ = MonitorForegroundAsync(_cts.Token);
    }

    private async Task MonitorForegroundAsync(CancellationToken token)
    {
        var debounce = Math.Clamp(_config.Capture.ForegroundDebounceMs, 300, 10_000);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(debounce, token);
                var info = Win32Api.GetForegroundInfo();
                if (string.IsNullOrWhiteSpace(info.Title)) continue;

                var key = new ForegroundKey(info.Handle, info.Title, info.ProcessName);
                if (key == _lastForeground) continue;
                _lastForeground = key;

                var elapsed = (DateTime.Now - _lastCaptureAt).TotalSeconds;
                if (elapsed >= Math.Max(1, _config.Capture.MinIntervalSeconds))
                    CaptureByTrigger(CaptureTrigger.ForegroundChange, info);
            }
            catch (OperationCanceledException) { break; }
            catch { /* 前台检测失败不影响循环 */ }
        }
    }

    public CaptureRecord? CaptureByTrigger(CaptureTrigger trigger, Win32Api.ForegroundInfo? known = null)
    {
        lock (_lock)
        {
            // 最小间隔节流：除手动抓拍外，避免短时间重复抓拍造成性能损耗
            if (trigger != CaptureTrigger.Manual &&
                (DateTime.Now - _lastCaptureAt).TotalSeconds < Math.Max(1, _config.Capture.MinIntervalSeconds))
                return null;

            _lastCaptureAt = DateTime.Now;
            var info = known ?? Win32Api.GetForegroundInfo();
            var record = new CaptureRecord
            {
                Timestamp = DateTime.Now,
                Trigger = trigger,
                ForegroundTitle = info.Title,
                ForegroundProcess = info.ProcessName
            };

            record.ScreenImage = CaptureScreen();
            if (_config.Capture.CameraEnabled && _config.Capture.CameraPhotoOnCapture)
                record.CameraImage = _camera.TakePhoto();

            _index.Add(record);
            Interlocked.Increment(ref _totalCaptures);
            SaveIndex();

            Captured?.Invoke(record);
            return record;
        }
    }

    private string? CaptureScreen()
    {
        try
        {
            var bounds = Screen.PrimaryScreen?.Bounds;
            if (bounds is null || bounds.Value.Width <= 0 || bounds.Value.Height <= 0) return null;

            using var bitmap = new Bitmap(bounds.Value.Width, bounds.Value.Height, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(bitmap);
            g.CopyFromScreen(bounds.Value.Location, Point.Empty, bounds.Value.Size, CopyPixelOperation.SourceCopy);

            var now = DateTime.Now;
            var dayDir = Path.Combine(_paths.Screenshots, now.ToString("yyyyMMdd"));
            Directory.CreateDirectory(dayDir);
            var fileName = $"scr_{now:HHmmss_fff}.jpg";
            var fullPath = Path.Combine(dayDir, fileName);

            var quality = Math.Clamp(_config.Capture.JpegQuality, 30, 95);
            using var encoderParams = new EncoderParameters(1);
            encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
            var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.MimeType == "image/jpeg");
            if (codec is null) bitmap.Save(fullPath, ImageFormat.Jpeg);
            else bitmap.Save(fullPath, codec, encoderParams);

            return Path.GetRelativePath(_paths.Root, fullPath).Replace('\\', '/');
        }
        catch
        {
            return null;
        }
    }

    private void SaveIndex()
    {
        try
        {
            // 索引只保留最近 2000 条，防止文件无限膨胀
            if (_index.Count > 2000)
                _index.RemoveRange(0, _index.Count - 2000);
            JsonStore.Save(_paths.CapturesIndex, _index);
        }
        catch { /* 忽略写失败 */ }
    }

    public IReadOnlyList<CaptureRecord> GetRecent(int count = 100)
    {
        count = Math.Clamp(count, 1, 2000);
        lock (_lock)
        {
            var n = Math.Min(count, _index.Count);
            var list = new List<CaptureRecord>(n);
            for (var i = _index.Count - 1; i >= _index.Count - n; i--)
                list.Add(_index[i]);
            return list;
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        _timer?.Dispose();
    }
}
