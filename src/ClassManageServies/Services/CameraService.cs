using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace ClassManageServies.Services;

/// <summary>
/// 摄像头拍照服务。每次拍照现场打开、拍完立即释放设备（避免长期占用摄像头与耗电）。
/// 设备缺失或异常时降级处理，并在 30 秒内不再重试，不影响截屏主流程。
/// </summary>
public sealed class CameraService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly CaptureOptions _opt;
    private readonly object _lock = new();
    private DateTime _lastDeviceProbe = DateTime.MinValue;
    private bool _deviceAvailable = true;
    private string _status = "未检测";
    private VideoCapture? _previewCap;

    public string Status => _status;

    /// <summary>录制中由录制服务提供最近一帧，避免重复打开正在占用的摄像头。</summary>
    public Func<Bitmap?>? FrameProvider { get; set; }

    public CameraService(AppPaths paths, CaptureOptions options)
    {
        _paths = paths;
        _opt = options;
    }

    /// <summary>拍摄一张照片，返回相对路径；失败返回 null。</summary>
    public string? TakePhoto()
    {
        if (!_opt.CameraEnabled || !_opt.CameraPhotoOnCapture) return null;
        lock (_lock)
        {
            // 探测节流：失败后 30 秒内不再重复尝试，减少性能损耗
            if (!_deviceAvailable && (DateTime.Now - _lastDeviceProbe).TotalSeconds < 30)
                return null;

            using var bitmap = GrabFrameLocked();
            if (bitmap is null) return null;

            try
            {
                var now = DateTime.Now;
                var fileName = $"cam_{now:yyyyMMdd_HHmmss_fff}.jpg";
                var fullPath = Path.Combine(_paths.CameraPhotos, fileName);
                Directory.CreateDirectory(_paths.CameraPhotos);
                SaveJpeg(bitmap, fullPath, Math.Clamp(_opt.JpegQuality, 30, 95));
                return Path.GetRelativePath(_paths.Root, fullPath).Replace('\\', '/');
            }
            catch
            {
                _deviceAvailable = false;
                _lastDeviceProbe = DateTime.Now;
                _status = "摄像头异常";
                return null;
            }
        }
    }

    /// <summary>
    /// 随机点名专用抓拍：不受"抓拍时拍照"开关与失败节流限制，
    /// 多等片刻让摄像头完成自动曝光，保存到指定目录并返回完整路径；失败返回 null。
    /// </summary>
    public string? TakeRollCallPhoto(string folder)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(folder);
                // 点名用更高分辨率抓拍（最高 1920x1080），全班合影时人物更清晰
                var wantW = Math.Max(_opt.CameraWidth, 1920);
                var wantH = Math.Max(_opt.CameraHeight, 1080);
                using var bitmap = GrabFrameLocked(settleMs: 150, width: wantW, height: wantH);
                if (bitmap is null) return null;

                var now = DateTime.Now;
                var fullPath = Path.Combine(folder, $"rollcall_{now:yyyyMMdd_HHmmss_fff}.jpg");
                SaveJpeg(bitmap, fullPath, Math.Clamp(_opt.JpegQuality + 10, 70, 95));
                return fullPath;
            }
            catch
            {
                _deviceAvailable = false;
                _lastDeviceProbe = DateTime.Now;
                _status = "摄像头异常";
                return null;
            }
        }
    }

    /// <summary>
    /// 打开摄像头抓取一帧并释放设备（调用方需持有 _lock）。
    /// settleMs &gt; 0 时首帧后再等待指定毫秒重新抓一帧，让自动曝光/对焦稳定，图片更清晰。
    /// </summary>
    private Bitmap? GrabFrameLocked(int settleMs = 0, int width = 0, int height = 0)
    {
        // 录制中：直接复用录制服务的最新帧（摄像头已被录制占用）
        var provider = FrameProvider;
        if (_previewCap is null && provider is not null)
        {
            try
            {
                var provided = provider();
                if (provided is not null)
                {
                    _deviceAvailable = true;
                    _status = "录制中共享画面";
                    return provided;
                }
            }
            catch { /* 回退常规抓拍 */ }
        }

        VideoCapture? capture = null;
        try
        {
            // 点名倒计时预览已打开摄像头时，直接复用同一设备，避免重复打开失败
            var reusePreview = _previewCap is not null;
            capture = reusePreview ? _previewCap : OpenCamera();
            if (capture is null || !capture.IsOpened())
            {
                _deviceAvailable = false;
                _lastDeviceProbe = DateTime.Now;
                _status = "无可用摄像头";
                return null;
            }

            if (!reusePreview)
            {
                var w = width > 0 ? width : _opt.CameraWidth;
                var h = height > 0 ? height : _opt.CameraHeight;
                capture.Set(VideoCaptureProperties.FrameWidth, w);
                capture.Set(VideoCaptureProperties.FrameHeight, h);
            }

            using var frame = new Mat();
            if (!capture.Read(frame) || frame.Empty())
            {
                _deviceAvailable = false;
                _lastDeviceProbe = DateTime.Now;
                _status = "读取帧失败";
                return null;
            }

            if (settleMs > 0)
            {
                try { Thread.Sleep(settleMs); } catch { }
                using var settled = new Mat();
                if (capture.Read(settled) && !settled.Empty())
                    settled.CopyTo(frame);
            }

            _deviceAvailable = true;
            _status = "正常";

            using var ms = frame.ToMemoryStream();
            using var img = Image.FromStream(ms);
            return new Bitmap(img);
        }
        catch
        {
            _deviceAvailable = false;
            _lastDeviceProbe = DateTime.Now;
            _status = "摄像头异常";
            return null;
        }
        finally
        {
            if (capture is not null && !ReferenceEquals(capture, _previewCap))
            {
                try { capture.Release(); capture.Dispose(); } catch { }
            }
        }
    }

    // ---------- 实时预览（随机点名倒计时用） ----------

    /// <summary>打开摄像头并保持，用于倒计时期间实时预览。返回是否成功。</summary>
    public bool StartPreview(int width = 0, int height = 0)
    {
        lock (_lock)
        {
            StopPreviewLocked();
            VideoCapture? cap = null;
            try
            {
                cap = new VideoCapture(_opt.CameraIndex, VideoCaptureAPIs.DSHOW);
                if (!cap.IsOpened())
                {
                    try { cap.Dispose(); } catch { }
                    cap = new VideoCapture(_opt.CameraIndex);
                }
                if (!cap.IsOpened())
                {
                    try { cap?.Dispose(); } catch { }
                    return false;
                }
                cap.Set(VideoCaptureProperties.FrameWidth, width > 0 ? width : _opt.CameraWidth);
                cap.Set(VideoCaptureProperties.FrameHeight, height > 0 ? height : _opt.CameraHeight);
                cap.Set(VideoCaptureProperties.Fps, 20);
                _previewCap = cap;
                _deviceAvailable = true;
                _status = "预览中";
                return true;
            }
            catch
            {
                try { cap?.Release(); cap?.Dispose(); } catch { }
                return false;
            }
        }
    }

    /// <summary>读取一帧预览画面写入调用方复用缓冲（BGR24）。</summary>
    public bool ReadPreviewFrame(PreviewFrame frame)
    {
        lock (_lock)
        {
            var cap = _previewCap;
            if (cap is null) return false;
            Mat? mat = null;
            Mat? conv = null;
            try
            {
                mat = new Mat();
                if (!cap.Read(mat) || mat.Empty()) return false;
                var src = mat;
                if (src.Type() != MatType.CV_8UC3)
                {
                    conv = new Mat();
                    Cv2.CvtColor(src, conv, src.Channels() == 4
                        ? ColorConversionCodes.BGRA2BGR
                        : ColorConversionCodes.GRAY2BGR);
                    src = conv;
                }
                var w = src.Width;
                var h = src.Height;
                var rowBytes = w * 3;
                var need = rowBytes * h;
                if (frame.Buffer.Length < need) frame.Buffer = new byte[need];
                var step = (int)src.Step();
                if (step == rowBytes)
                {
                    Marshal.Copy(src.Data, frame.Buffer, 0, need);
                }
                else
                {
                    for (var y = 0; y < h; y++)
                        Marshal.Copy(IntPtr.Add(src.Data, y * step), frame.Buffer, y * rowBytes, rowBytes);
                }
                frame.Width = w;
                frame.Height = h;
                frame.Stride = rowBytes;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { mat?.Dispose(); } catch { }
                try { conv?.Dispose(); } catch { }
            }
        }
    }

    public void StopPreview()
    {
        lock (_lock) StopPreviewLocked();
    }

    private void StopPreviewLocked()
    {
        try { _previewCap?.Release(); } catch { }
        try { _previewCap?.Dispose(); } catch { }
        _previewCap = null;
    }

    private VideoCapture? OpenCamera()
    {
        // 优先 DirectShow（打开快、兼容性好），失败再尝试系统默认后端
        try
        {
            var c = new VideoCapture(_opt.CameraIndex, VideoCaptureAPIs.DSHOW);
            if (c.IsOpened()) return c;
            c.Dispose();
        }
        catch { /* 回退默认后端 */ }

        return new VideoCapture(_opt.CameraIndex);
    }

    /// <summary>切换摄像头后清空失败探测节流，下一次抓拍立即重试。</summary>
    public void ResetProbe()
    {
        lock (_lock)
        {
            _deviceAvailable = true;
            _lastDeviceProbe = DateTime.MinValue;
            _status = "未检测";
        }
    }

    /// <summary>探测可用摄像头索引（阻塞，建议在后台线程调用）。</summary>
    public static List<int> ProbeCameras(int max = 4)
    {
        var list = new List<int>();
        for (var i = 0; i < max; i++)
        {
            VideoCapture? c = null;
            try
            {
                c = new VideoCapture(i, VideoCaptureAPIs.DSHOW);
                if (!c.IsOpened())
                {
                    c.Dispose();
                    c = new VideoCapture(i);
                }
                if (c.IsOpened()) list.Add(i);
            }
            catch { /* 忽略单个设备探测失败 */ }
            finally
            {
                try { c?.Release(); c?.Dispose(); } catch { }
            }
        }
        return list;
    }

    private static void SaveJpeg(Image image, string path, int quality)
    {
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
        var codec = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(c => c.MimeType == "image/jpeg");
        if (codec is null) image.Save(path, ImageFormat.Jpeg);
        else image.Save(path, codec, encoderParams);
    }

    public void Dispose()
    {
        lock (_lock) StopPreviewLocked();
    }
}
