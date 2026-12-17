using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClassManageServies.Services;

/// <summary>一帧原始像素数据的复用缓冲（BGR24，行跨度 Stride）。</summary>
public sealed class PreviewFrame
{
    public byte[] Buffer = Array.Empty<byte>();
    public int Width;
    public int Height;
    public int Stride;
}

/// <summary>
/// 录屏实时预览：用 GDI StretchBlt 直接把桌面缩放到小图（不分配整屏位图）。
/// 复用同一块 GDI 位图与字节缓冲；<see cref="CaptureRaw"/> 只负责抓帧到字节缓冲，
/// 由调用方在 UI 线程写入 WriteableBitmap（WriteableBitmap 有线程亲和性，不能跨线程写）。
/// 抓屏失败返回 false，不影响录制主流程。
/// </summary>
public static class ScreenPreview
{
    private const int StretchModeColorOnColor = 3;
    private const uint SrcCopy = 0x00CC0020;

    // 预览消费者可能不止一个（自习页 + 放大预览窗口），用锁保护共享的 GDI 位图
    private static readonly object Sync = new();
    private static Bitmap? _scratch;
    private static string? _lastError;

    /// <summary>最近一次抓屏错误（用于排查预览失败原因）。</summary>
    public static string? LastError => _lastError;

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest,
        IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    /// <summary>按主屏比例计算预览目标尺寸，用于创建/校验 WriteableBitmap。</summary>
    public static bool GetPreviewSize(int targetWidth, out int w, out int h)
    {
        w = h = 0;
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        if (screen is null) return false;
        var b = screen.Bounds;
        if (b.Width <= 0 || b.Height <= 0) return false;
        targetWidth = Math.Clamp(targetWidth, 160, 1920);
        var scale = Math.Min(1.0, targetWidth / (double)b.Width);
        w = Math.Max(1, (int)Math.Round(b.Width * scale));
        h = Math.Max(1, (int)Math.Round(b.Height * scale));
        return true;
    }

    /// <summary>
    /// 抓取主屏当前画面缩放后写入调用方的复用字节缓冲（可在后台线程调用）。
    /// 抓到后需回到 UI 线程用 WriteableBitmap.WritePixels 写入位图。
    /// </summary>
    public static bool CaptureRaw(int targetWidth, PreviewFrame frame)
    {
        lock (Sync)
        {
            try
            {
                var screen = System.Windows.Forms.Screen.PrimaryScreen;
                if (screen is null) return false;
                var b = screen.Bounds;
                if (b.Width <= 0 || b.Height <= 0) return false;

                targetWidth = Math.Clamp(targetWidth, 160, 1920);
                var scale = Math.Min(1.0, targetWidth / (double)b.Width);
                var w = Math.Max(1, (int)Math.Round(b.Width * scale));
                var h = Math.Max(1, (int)Math.Round(b.Height * scale));

                if (_scratch is null || _scratch.Width != w || _scratch.Height != h)
                {
                    _scratch?.Dispose();
                    _scratch = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                }

                using (var g = Graphics.FromImage(_scratch))
                {
                    var hdcDest = g.GetHdc();
                    var hdcSrc = GetDC(IntPtr.Zero);
                    try
                    {
                        SetStretchBltMode(hdcDest, StretchModeColorOnColor);
                        StretchBlt(hdcDest, 0, 0, w, h, hdcSrc, b.Left, b.Top, b.Width, b.Height, SrcCopy);
                    }
                    finally
                    {
                        ReleaseDC(IntPtr.Zero, hdcSrc);
                        g.ReleaseHdc(hdcDest);
                    }
                }

                var rect = new Rectangle(0, 0, w, h);
                var data = _scratch.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                try
                {
                    var stride = data.Stride;
                    var need = Math.Abs(stride) * h;
                    if (frame.Buffer.Length < need) frame.Buffer = new byte[need];
                    Marshal.Copy(data.Scan0, frame.Buffer, 0, need);
                    frame.Width = w;
                    frame.Height = h;
                    frame.Stride = stride;
                    _lastError = null;
                    return true;
                }
                finally
                {
                    _scratch.UnlockBits(data);
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// 抓取主屏当前画面并直接写入复用的 WriteableBitmap。
    /// 注意：必须在 UI 线程调用（WriteableBitmap 有线程亲和性），否则会抛异常返回 false。
    /// </summary>
    public static bool TryCaptureTo(int targetWidth, WriteableBitmap target, out int w, out int h)
    {
        w = h = 0;
        var frame = new PreviewFrame();
        if (!CaptureRaw(targetWidth, frame)) return false;
        if (target.PixelWidth != frame.Width || target.PixelHeight != frame.Height) return false;
        w = frame.Width;
        h = frame.Height;
        try
        {
            target.WritePixels(new Int32Rect(0, 0, w, h), frame.Buffer, frame.Stride, 0);
            return true;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 低频抓取主屏并缩放到 targetWidth，返回独立的 GDI 位图（调用方负责 Dispose）。
    /// 供人物分析等低频采样使用，不与实时预览争用复用缓冲。
    /// </summary>
    public static System.Drawing.Bitmap? CaptureBitmap(int targetWidth)
    {
        try
        {
            var screen = System.Windows.Forms.Screen.PrimaryScreen;
            if (screen is null) return null;
            var b = screen.Bounds;
            if (b.Width <= 0 || b.Height <= 0) return null;

            targetWidth = Math.Clamp(targetWidth, 160, 1920);
            var scale = Math.Min(1.0, targetWidth / (double)b.Width);
            var w = Math.Max(1, (int)Math.Round(b.Width * scale));
            var h = Math.Max(1, (int)Math.Round(b.Height * scale));

            var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                using var g = Graphics.FromImage(bmp);
                var hdcDest = g.GetHdc();
                var hdcSrc = GetDC(IntPtr.Zero);
                try
                {
                    SetStretchBltMode(hdcDest, StretchModeColorOnColor);
                    StretchBlt(hdcDest, 0, 0, w, h, hdcSrc, b.Left, b.Top, b.Width, b.Height, SrcCopy);
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, hdcSrc);
                    g.ReleaseHdc(hdcDest);
                }
                return bmp;
            }
            catch
            {
                bmp.Dispose();
                return null;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>抓取主屏并缩放到 targetWidth，返回冻结的位图（兼容旧的调用方式）。</summary>
    public static BitmapSource? Capture(int targetWidth = 640)
    {
        lock (Sync)
        {
            try
            {
                var screen = System.Windows.Forms.Screen.PrimaryScreen;
                if (screen is null) return null;
                var b = screen.Bounds;
                if (b.Width <= 0 || b.Height <= 0) return null;

                targetWidth = Math.Clamp(targetWidth, 160, 1920);
                var scale = Math.Min(1.0, targetWidth / (double)b.Width);
                var w = Math.Max(1, (int)Math.Round(b.Width * scale));
                var h = Math.Max(1, (int)Math.Round(b.Height * scale));

                using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    var hdcDest = g.GetHdc();
                    var hdcSrc = GetDC(IntPtr.Zero);
                    try
                    {
                        SetStretchBltMode(hdcDest, StretchModeColorOnColor);
                        StretchBlt(hdcDest, 0, 0, w, h, hdcSrc, b.Left, b.Top, b.Width, b.Height, SrcCopy);
                    }
                    finally
                    {
                        ReleaseDC(IntPtr.Zero, hdcSrc);
                        g.ReleaseHdc(hdcDest);
                    }
                }

                var rect = new Rectangle(0, 0, w, h);
                var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                try
                {
                    var stride = data.Stride;
                    var buffer = new byte[Math.Abs(stride) * h];
                    Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
                    var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, buffer, stride);
                    source.Freeze();
                    return source;
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
