using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;

namespace ClassManageServies.Services;

/// <summary>一次随机点名的结果。</summary>
public sealed class RollCallResult
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";
    /// <summary>现场拍摄的原始照片路径。</summary>
    public string PhotoPath { get; init; } = "";
    /// <summary>带选中框的现场照片路径。</summary>
    public string AnnotatedPath { get; init; } = "";
    /// <summary>抽中人物局部放大图路径。</summary>
    public string CropPath { get; init; } = "";
    public int PersonCount { get; init; }
    /// <summary>抽中人物序号（从 1 开始）。</summary>
    public int PickedIndex { get; init; }
    public Rectangle PickedBox { get; init; }
    public float Confidence { get; init; }
    public DateTime Time { get; init; } = DateTime.Now;
}

/// <summary>
/// 随机点名：摄像头拍照 → NanoDet-Plus 检测画面中的全部人物身体 → 随机抽取一位 →
/// 裁剪其人物区域并放大保存。检测模型按需懒加载，仅在点名时占用 CPU。
/// 所有照片保存在 数据根目录/rec/rollcall 下。
/// </summary>
public sealed class RollCallService : IDisposable
{
    private readonly AppConfig _config;
    private readonly AppPaths _paths;
    private readonly CameraService _camera;
    private readonly object _lock = new();
    private PersonDetector? _detector;
    private bool _disposed;

    public RollCallService(AppConfig config, AppPaths paths, CameraService camera)
    {
        _config = config;
        _paths = paths;
        _camera = camera;
    }

    private PersonDetector? EnsureDetector()
    {
        if (_detector is not null) return _detector;
        try
        {
            var modelPath = PersonDetector.ResolveModelPath(_config.Study.PersonModelPath);
            if (modelPath is null) return null;
            // 点名是一次性任务，可用多线程加速推理（上限 4，避免占满 CPU）
            var threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            _detector = new PersonDetector(modelPath, threads);
            return _detector;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>拍照、检测人物并随机抽取一位（阻塞，请在后台线程调用）。</summary>
    public RollCallResult CaptureAndPick()
    {
        if (_disposed) return new RollCallResult { Error = "服务已停止" };

        lock (_lock)
        {
            var now = DateTime.Now;
            var folder = _paths.RollCall;
            string photoPath;
            try
            {
                photoPath = _camera.TakeRollCallPhoto(folder) ?? "";
            }
            catch
            {
                photoPath = "";
            }
            if (photoPath.Length == 0 || !File.Exists(photoPath))
                return new RollCallResult
                {
                    Error = "摄像头未就绪或拍照失败，请检查摄像头连接及设置中的摄像头编号",
                    Time = now
                };

            try
            {
                using var bmp = new Bitmap(photoPath);
                var detector = EnsureDetector();
                if (detector is null)
                    return new RollCallResult
                    {
                        PhotoPath = photoPath,
                        Error = "人物检测模型不可用（tools/models/nanodet.onnx 缺失或加载失败）",
                        Time = now
                    };

                var threshold = _config.Study.PersonConfidence;
                if (threshold <= 0.05 || threshold >= 0.95) threshold = 0.35;
                var detections = detector.Detect(bmp, threshold);
                if (detections.Count == 0)
                    return new RollCallResult
                    {
                        PhotoPath = photoPath,
                        Error = "画面中未检测到人物，请让同学面向摄像头后重试",
                        Time = now
                    };

                var pickedIndex = Random.Shared.Next(detections.Count);
                var picked = detections[pickedIndex];

                // 裁剪区域：在检测框基础上左右外扩 12%、上下外扩 8%，并限制在图片范围内
                var box = Rectangle.Intersect(picked.Box, new Rectangle(0, 0, bmp.Width, bmp.Height));
                if (box.Width < 2 || box.Height < 2)
                    box = picked.Box;
                var padX = (int)(box.Width * 0.16);
                var padY = (int)(box.Height * 0.10);
                var cropRect = Rectangle.Intersect(
                    new Rectangle(box.X - padX, box.Y - padY, box.Width + padX * 2, box.Height + padY * 2),
                    new Rectangle(0, 0, bmp.Width, bmp.Height));
                if (cropRect.Width < 4 || cropRect.Height < 4)
                    cropRect = Rectangle.Intersect(box, new Rectangle(0, 0, bmp.Width, bmp.Height));
                if (cropRect.Width < 4 || cropRect.Height < 4)
                    return new RollCallResult
                    {
                        PhotoPath = photoPath,
                        Error = "抽中的人物区域过小，无法裁剪显示",
                        Time = now
                    };

                var stamp = now.ToString("yyyyMMdd_HHmmss_fff");
                var cropPath = Path.Combine(folder, $"picked_{stamp}.jpg");
                using (var crop = bmp.Clone(cropRect, bmp.PixelFormat))
                {
                    // 全班 50+ 人时人物在合影中很小：对局部图做高质量放大（最多 2.5 倍），显示更清晰
                    var scale = Math.Min(2.5, Math.Max(1.0, 760.0 / Math.Max(1, crop.Height)));
                    if (scale > 1.05)
                    {
                        var ow = Math.Max(1, (int)Math.Round(crop.Width * scale));
                        var oh = Math.Max(1, (int)Math.Round(crop.Height * scale));
                        using var big = new Bitmap(ow, oh, PixelFormat.Format24bppRgb);
                        using (var g = Graphics.FromImage(big))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.HighQuality;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(crop, new Rectangle(0, 0, ow, oh));
                        }
                        SaveJpeg(big, cropPath, 94);
                    }
                    else
                    {
                        SaveJpeg(crop, cropPath, 93);
                    }
                }

                // 生成一张带选中框的现场照片，便于核对抽中位置
                var annotatedPath = Path.Combine(folder, $"picked_{stamp}_box.jpg");
                using (var annotated = new Bitmap(bmp))
                using (var g = Graphics.FromImage(annotated))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    var penWidth = Math.Max(3f, annotated.Width / 260f);
                    using var pen = new Pen(Color.FromArgb(255, 22, 93, 255), penWidth);
                    g.DrawRectangle(pen, box.X, box.Y, Math.Max(1, box.Width), Math.Max(1, box.Height));
                    SaveJpeg(annotated, annotatedPath, 88);
                }

                return new RollCallResult
                {
                    Ok = true,
                    PhotoPath = photoPath,
                    AnnotatedPath = annotatedPath,
                    CropPath = cropPath,
                    PersonCount = detections.Count,
                    PickedIndex = pickedIndex + 1,
                    PickedBox = box,
                    Confidence = picked.Confidence,
                    Time = now
                };
            }
            catch (Exception ex)
            {
                return new RollCallResult
                {
                    PhotoPath = photoPath,
                    Error = "分析失败：" + ex.Message,
                    Time = now
                };
            }
        }
    }

    private static void SaveJpeg(Image image, string path, int quality)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        using var encoderParams = new EncoderParameters(1);
        encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(quality, 30, 98));
        var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.MimeType == "image/jpeg");
        if (codec is null) image.Save(path, ImageFormat.Jpeg);
        else image.Save(path, codec, encoderParams);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _detector?.Dispose(); } catch { }
        _detector = null;
    }
}
