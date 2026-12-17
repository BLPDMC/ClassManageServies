using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace ClassManageServies.Services;

/// <summary>
/// 轻量人物检测器：NanoDet-Plus 416（COCO，取 person 类）。
/// 模型仅 3.7MB、输入 416×416，CPU 单线程推理约 12ms，远低于旧版 YOLO11n（约 80ms）；
/// 不依赖人脸清晰度，检测人体轮廓。按需懒加载，默认关闭时零开销。
/// </summary>
public sealed class PersonDetector : IDisposable
{
    public readonly record struct Detection(Rectangle Box, float Confidence);

    private const int InputSize = 416;
    private const int RegMax = 7;
    private const int RegBins = RegMax + 1;   // 8
    private const int PersonClass = 0;        // COCO person
    private const float NmsIoU = 0.5f;
    private const int MaxPersons = 30;

    // NanoDet 预处理：RGB 均值/方差（与 OpenCV Zoo 官方 demo 一致）
    private static readonly float[] Mean = { 103.53f, 116.28f, 123.675f };
    private static readonly float[] Std = { 57.375f, 57.12f, 58.395f };
    private static readonly int[] Strides = { 8, 16, 32 };

    private readonly SessionOptions _options;
    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string[] _outputNames;   // [cls8, cls16, cls32, reg8, reg16, reg32]
    private readonly float[] _inputBuffer = new float[3 * InputSize * InputSize];
    private readonly byte[] _rawBuffer = new byte[InputSize * InputSize * 3];
    private readonly object _lock = new();
    private bool _disposed;

    public PersonDetector(string modelPath, int threads)
    {
        _options = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(threads, 1, 4),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        _session = new InferenceSession(modelPath, _options);
        _inputName = _session.InputMetadata.Keys.FirstOrDefault() ?? "input.1";

        // 按输出形状自动识别分类/回归头：分类最后一维 80，回归最后一维 32；
        // 按锚点数量从多到少排序，对应 stride 8/16/32（416 输入为 52x52、26x26、13x13）。
        var clsNames = new List<string>();
        var regNames = new List<(string Name, int Anchors)>();
        var clsList = new List<(string Name, int Anchors)>();
        foreach (var kv in _session.OutputMetadata)
        {
            var dims = kv.Value.Dimensions;
            if (dims.Length != 3) continue;
            if (dims[2] == 80) clsList.Add((kv.Key, dims[1]));
            else if (dims[2] == RegBins * 4) regNames.Add((kv.Key, dims[1]));
        }
        foreach (var c in clsList.OrderByDescending(x => x.Anchors)) clsNames.Add(c.Name);
        regNames = regNames.OrderByDescending(x => x.Anchors).ToList();
        if (clsNames.Count != Strides.Length || regNames.Count != Strides.Length)
        {
            throw new InvalidOperationException(
                $"模型输出结构不符合 NanoDet 预期（分类 {clsNames.Count} 个，回归 {regNames.Count} 个）");
        }
        _outputNames = clsNames.Concat(regNames.Select(r => r.Name)).ToArray();
    }

    /// <summary>解析模型路径（相对程序目录或绝对路径），不存在返回 null。</summary>
    public static string? ResolveModelPath(string configured)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(configured)) return null;
            var path = Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(AppContext.BaseDirectory, configured);
            return File.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>在 Bitmap 上检测人物身体，返回原图坐标系下的边界框列表。</summary>
    public List<Detection> Detect(Bitmap bitmap, double threshold)
    {
        var result = new List<Detection>();
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return result;
        var conf = (float)Math.Clamp(threshold, 0.05, 0.95);

        lock (_lock)
        {
            if (_disposed) return result;
            try
            {
                using var src = BitmapConverter.ToMat(bitmap); // BGR 8UC3
                var srcW = src.Width;
                var srcH = src.Height;
                if (srcW <= 0 || srcH <= 0) return result;

                // letterbox 到 416x416（保持比例，空白填 0），并转 RGB
                var scale = Math.Min(InputSize / (float)srcW, InputSize / (float)srcH);
                var nw = Math.Max(1, (int)Math.Round(srcW * scale));
                var nh = Math.Max(1, (int)Math.Round(srcH * scale));
                var padX = (InputSize - nw) / 2;
                var padY = (InputSize - nh) / 2;

                using var resized = new Mat();
                Cv2.Resize(src, resized, new OpenCvSharp.Size(nw, nh), 0, 0, InterpolationFlags.Area);
                using var canvas = new Mat(InputSize, InputSize, MatType.CV_8UC3, new Scalar(0, 0, 0));
                using (var roi = new Mat(canvas, new OpenCvSharp.Rect(padX, padY, nw, nh)))
                    resized.CopyTo(roi);

                // BGR -> RGB，归一化 (x - mean) / std，HWC -> CHW float
                var need = InputSize * InputSize * 3;
                if (_rawBuffer.Length < need) return result; // 不会发生
                Marshal.Copy(canvas.Data, _rawBuffer, 0, need);

                var pixels = InputSize * InputSize;
                var input = _inputBuffer;
                var m0 = Mean[0]; var m1 = Mean[1]; var m2 = Mean[2];
                var s0 = Std[0]; var s1 = Std[1]; var s2 = Std[2];
                for (var i = 0; i < pixels; i++)
                {
                    var o = i * 3;
                    var b = _rawBuffer[o];
                    var g = _rawBuffer[o + 1];
                    var r = _rawBuffer[o + 2];
                    input[i] = (r - m0) / s0;
                    input[pixels + i] = (g - m1) / s1;
                    input[2 * pixels + i] = (b - m2) / s2;
                }

                var tensor = new DenseTensor<float>(input, new[] { 1, 3, InputSize, InputSize });
                var inputs = new List<NamedOnnxValue>
                {
                    NamedOnnxValue.CreateFromTensor(_inputName, tensor)
                };
                using var outputs = _session.Run(inputs, _outputNames);
                if (outputs.Count < 6) return result;

                var candidates = new List<Detection>();
                for (var level = 0; level < Strides.Length; level++)
                {
                    var stride = Strides[level];
                    var clsTensor = outputs[level].AsTensor<float>() as DenseTensor<float>;
                    var regTensor = outputs[Strides.Length + level].AsTensor<float>() as DenseTensor<float>;
                    if (clsTensor is null || regTensor is null) continue;

                    var cls = clsTensor.Buffer.Span;
                    var reg = regTensor.Buffer.Span;
                    var anchors = clsTensor.Dimensions[1]; // [1, anchors, 80]
                    var clsStride = 80;
                    var regStride = RegBins * 4;
                    if (cls.Length < anchors * clsStride || reg.Length < anchors * regStride) continue;

                    var featW = InputSize / stride;
                    for (var a = 0; a < anchors; a++)
                    {
                        var score = cls[a * clsStride + PersonClass];
                        if (score < conf) continue;

                        // 中心点：与 NanoDet 锚点生成公式一致
                        var ax = (a % featW) * stride + 0.5f * (stride - 1);
                        var ay = (a / featW) * stride + 0.5f * (stride - 1);

                        var regBase = a * regStride;
                        var dl = Distance(reg, regBase) * stride;
                        var dt = Distance(reg, regBase + RegBins) * stride;
                        var dr = Distance(reg, regBase + RegBins * 2) * stride;
                        var db = Distance(reg, regBase + RegBins * 3) * stride;

                        var x1 = (ax - dl - padX) / scale;
                        var y1 = (ay - dt - padY) / scale;
                        var x2 = (ax + dr - padX) / scale;
                        var y2 = (ay + db - padY) / scale;
                        x1 = Math.Clamp(x1, 0, srcW - 1);
                        y1 = Math.Clamp(y1, 0, srcH - 1);
                        x2 = Math.Clamp(x2, 0, srcW);
                        y2 = Math.Clamp(y2, 0, srcH);

                        var rw = (int)Math.Round(x2 - x1);
                        var rh = (int)Math.Round(y2 - y1);
                        if (rw < 10 || rh < 16) continue;

                        candidates.Add(new Detection(
                            new Rectangle((int)Math.Round(x1), (int)Math.Round(y1), rw, rh), score));
                    }
                }

                if (candidates.Count == 0) return result;

                candidates.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));
                foreach (var c in candidates)
                {
                    var keep = true;
                    foreach (var k in result)
                    {
                        if (IoU(c.Box, k.Box) > NmsIoU) { keep = false; break; }
                    }
                    if (!keep) continue;
                    result.Add(c);
                    if (result.Count >= MaxPersons) break;
                }
            }
            catch
            {
                // 推理失败不向上抛，避免影响录制与界面
            }
        }
        return result;
    }

    /// <summary>对单个方向（8 个 bin）做 softmax 并按 0..7 加权求和，返回像素距离（未乘 stride）。</summary>
    private static float Distance(ReadOnlySpan<float> reg, int offset)
    {
        var max = float.NegativeInfinity;
        for (var i = 0; i < RegBins; i++)
        {
            var v = reg[offset + i];
            if (v > max) max = v;
        }
        var sum = 0f;
        var weighted = 0f;
        for (var i = 0; i < RegBins; i++)
        {
            var e = MathF.Exp(reg[offset + i] - max);
            sum += e;
            weighted += e * i;
        }
        return sum <= 0 ? 0 : weighted / sum;
    }

    private static float IoU(Rectangle a, Rectangle b)
    {
        var x1 = Math.Max(a.Left, b.Left);
        var y1 = Math.Max(a.Top, b.Top);
        var x2 = Math.Min(a.Right, b.Right);
        var y2 = Math.Min(a.Bottom, b.Bottom);
        var iw = Math.Max(0, x2 - x1);
        var ih = Math.Max(0, y2 - y1);
        var inter = (float)iw * ih;
        if (inter <= 0) return 0;
        var union = (float)a.Width * a.Height + (float)b.Width * b.Height - inter;
        return union <= 0 ? 0 : inter / union;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try { _session.Dispose(); } catch { }
            try { _options.Dispose(); } catch { }
        }
    }
}
