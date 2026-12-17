using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace ClassManageServies.Services;

/// <summary>
/// 人物分析（默认关闭，低开销）：
/// - 自习录制中：按 PersonSampleSeconds 低频取摄像头当前帧检测人物身体（NanoDet-Plus CPU），
///   命中时保存标注图，并记录出现时间段；录制结束拼接完成后，把对应片段裁剪归档；
/// - 空闲（未录制）时：逐个分析摄像头抓拍照片，命中人物的照片归档；
/// - 所有归档位于 数据根目录/rec/person 下。
/// </summary>
public sealed class PersonAnalysisService : IDisposable
{
    private readonly AppConfig _config;
    private readonly AppPaths _paths;
    private readonly StudyRecordingService _study;
    private readonly object _lock = new();
    private readonly ConcurrentQueue<StudySession> _finalized = new();
    private readonly Dictionary<string, List<(double Start, double End)>> _spans = new();
    private readonly HashSet<string> _cameraScanned = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _cts;
    private Task? _worker;
    private PersonDetector? _detector;
    private string? _detectorError;
    private DateTime _detectorFailAt = DateTime.MinValue;
    private bool _stateLoaded;
    private string? _currentSessionId;
    private DateTime _lastSampleAt = DateTime.MinValue;
    private DateTime _lastIdleScanAt = DateTime.MinValue;
    private int _archivedImages;
    private int _archivedClips;

    public int ArchivedImages => Volatile.Read(ref _archivedImages);
    public int ArchivedClips => Volatile.Read(ref _archivedClips);

    public PersonAnalysisService(AppConfig config, AppPaths paths, StudyRecordingService study)
    {
        _config = config;
        _paths = paths;
        _study = study;
        _study.SessionFinalized += OnSessionFinalized;
    }

    /// <summary>界面展示用状态。</summary>
    public string Status
    {
        get
        {
            if (!_config.Study.PersonAnalysis) return "关闭";
            if (_detectorError is not null) return "不可用";
            if (_study.IsRecording) return "录制采样";
            return _detector is null ? "待机" : "空闲扫描";
        }
    }

    public void Start()
    {
        if (_worker is not null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _worker = Task.Factory.StartNew(() => WorkerLoop(token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void WorkerLoop(CancellationToken token)
    {
        try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch { }
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_config.Study.PersonAnalysis)
                {
                    if (_study.IsRecording) RecordingTick();
                    else IdleTick();
                }
            }
            catch (OperationCanceledException) { break; }
            catch { /* 分析失败不影响主流程 */ }

            try { Thread.Sleep(1000); }
            catch { break; }
        }
    }

    // ---------- 录制中采样 ----------

    private void RecordingTick()
    {
        var current = _study.Current;
        if (current is null || !current.IsRecording) return;

        if (_currentSessionId != current.Id)
        {
            _currentSessionId = current.Id;
            _lastSampleAt = DateTime.MinValue;
            lock (_lock) _spans[current.Id] = new List<(double, double)>();
        }

        var now = DateTime.Now;
        var interval = Math.Clamp(_config.Study.PersonSampleSeconds, 2, 120);
        if (_lastSampleAt != DateTime.MinValue && (now - _lastSampleAt).TotalSeconds < interval) return;
        _lastSampleAt = now;

        var detector = EnsureDetector();
        if (detector is null) return;

        // 录制的是摄像头画面，直接取录制服务的最新帧
        using var bmp = _study.TryGrabFrameBitmap();
        if (bmp is null) return;

        var dets = detector.Detect(bmp, _config.Study.PersonConfidence);
        if (dets.Count == 0) return;

        var offset = Math.Max(0, (now - current.StartedAt).TotalSeconds);
        var spanEnd = offset + interval;
        lock (_lock)
        {
            if (!_spans.TryGetValue(current.Id, out var list))
            {
                list = new List<(double, double)>();
                _spans[current.Id] = list;
            }
            list.Add((offset, spanEnd));
        }

        try
        {
            var dir = Path.Combine(_paths.PersonRecording, current.Id, "images");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"person_{now:yyyyMMdd_HHmmss_fff}.jpg");
            SaveAnnotated(bmp, dets, path);
            Interlocked.Increment(ref _archivedImages);
        }
        catch { /* 保存失败忽略 */ }
    }

    // ---------- 空闲：局部视频归档 + 摄像头照片分析 ----------

    private void IdleTick()
    {
        // 录制结束后的会话：裁剪人物出现时间段对应的视频片段
        if (_finalized.TryDequeue(out var session))
        {
            CutClips(session);
            return;
        }

        if (!_config.Study.PersonIdleScan) return;
        var now = DateTime.Now;
        if (_lastIdleScanAt != DateTime.MinValue && (now - _lastIdleScanAt).TotalSeconds < 5) return;
        _lastIdleScanAt = now;

        var detector = EnsureDetector();
        if (detector is null) return;

        EnsureStateLoaded();

        string? next = null;
        try
        {
            if (Directory.Exists(_paths.CameraPhotos))
            {
                foreach (var f in Directory.EnumerateFiles(_paths.CameraPhotos, "*.jpg")
                             .OrderBy(x => x, StringComparer.Ordinal))
                {
                    if (!_cameraScanned.Contains(Path.GetFileName(f)))
                    {
                        next = f;
                        break;
                    }
                }
            }
        }
        catch { }

        if (next is null) return;
        var name = Path.GetFileName(next);
        try
        {
            using var bmp = new Bitmap(next);
            var dets = detector.Detect(bmp, _config.Study.PersonConfidence);
            _cameraScanned.Add(name);
            if (dets.Count > 0)
            {
                Directory.CreateDirectory(_paths.PersonCamera);
                SaveAnnotated(bmp, dets, Path.Combine(_paths.PersonCamera, name));
                Interlocked.Increment(ref _archivedImages);
            }
            SaveState();
        }
        catch
        {
            // 坏图也标记，避免反复尝试
            _cameraScanned.Add(name);
            SaveState();
        }
    }

    private void EnsureStateLoaded()
    {
        if (_stateLoaded) return;
        _stateLoaded = true;
        try
        {
            var list = JsonStore.Load(_paths.PersonScanState, () => new List<string>());
            foreach (var n in list)
                if (!string.IsNullOrWhiteSpace(n)) _cameraScanned.Add(n);
        }
        catch { /* 忽略 */ }
    }

    private void SaveState()
    {
        try
        {
            List<string> list;
            if (_cameraScanned.Count > 50000)
            {
                list = _cameraScanned.OrderByDescending(x => x, StringComparer.Ordinal).Take(50000).ToList();
                _cameraScanned.Clear();
                foreach (var n in list) _cameraScanned.Add(n);
            }
            else
            {
                list = _cameraScanned.ToList();
            }
            JsonStore.Save(_paths.PersonScanState, list);
        }
        catch { /* 忽略 */ }
    }

    private void OnSessionFinalized(StudySession session) => _finalized.Enqueue(session);

    private void CutClips(StudySession session)
    {
        List<(double Start, double End)>? raw;
        lock (_lock)
        {
            if (!_spans.TryGetValue(session.Id, out raw)) return;
            _spans.Remove(session.Id);
        }
        if (raw is null || raw.Count == 0) return;

        var sessionDir = Path.Combine(_paths.Recordings, session.Id);
        var mergedPath = Path.Combine(sessionDir, "merged.mp4");
        if (!File.Exists(mergedPath)) return;

        var ffmpeg = FfmpegTools.ResolvePath(_config.Study.FfmpegPath);
        if (ffmpeg is null) return;

        var gap = Math.Max(3.0, Math.Clamp(_config.Study.PersonSampleSeconds, 2, 120) * 1.5);
        var spans = MergeSpans(raw, gap);
        var outDir = Path.Combine(_paths.PersonRecording, session.Id, "clips");
        Directory.CreateDirectory(outDir);

        var idx = 1;
        foreach (var (start, end) in spans)
        {
            var ss = Math.Max(0, start - 1.5);
            var dur = Math.Max(2.0, end - ss + 1.5);
            var ssText = ss.ToString("0.###", CultureInfo.InvariantCulture);
            var durText = dur.ToString("0.###", CultureInfo.InvariantCulture);
            var outPath = Path.Combine(outDir, $"person_{idx:000}.mp4");
            try
            {
                if (File.Exists(outPath)) File.Delete(outPath);
            }
            catch { }

            var copy = FfmpegTools.Run(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-ss", ssText, "-t", durText, "-i", mergedPath,
                "-c", "copy", "-movflags", "+faststart", outPath
            }, 5 * 60 * 1000);

            var ok = copy.ExitCode == 0 && File.Exists(outPath) && new FileInfo(outPath).Length >= 1024;
            if (!ok)
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                var reencode = FfmpegTools.Run(ffmpeg, new[]
                {
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-ss", ssText, "-t", durText, "-i", mergedPath,
                    "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", outPath
                }, 10 * 60 * 1000);
                ok = reencode.ExitCode == 0 && File.Exists(outPath) && new FileInfo(outPath).Length >= 1024;
            }

            if (ok)
            {
                Interlocked.Increment(ref _archivedClips);
                idx++;
            }
            else
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
            }
        }
    }

    private static List<(double Start, double End)> MergeSpans(List<(double Start, double End)> raw, double gap)
    {
        var sorted = raw.OrderBy(s => s.Start).ToList();
        var merged = new List<(double Start, double End)>();
        foreach (var s in sorted)
        {
            if (merged.Count == 0)
            {
                merged.Add(s);
                continue;
            }
            var last = merged[^1];
            if (s.Start <= last.End + gap) merged[^1] = (last.Start, Math.Max(last.End, s.End));
            else merged.Add(s);
        }
        return merged;
    }

    // ---------- 模型加载 / 绘制 ----------

    private PersonDetector? EnsureDetector()
    {
        if (_detector is not null) return _detector;
        lock (_lock)
        {
            if (_detector is not null) return _detector;
            if (_detectorError is not null && (DateTime.Now - _detectorFailAt).TotalSeconds < 60) return null;

            var model = PersonDetector.ResolveModelPath(_config.Study.PersonModelPath);
            if (model is null)
            {
                _detectorError = "模型缺失";
                _detectorFailAt = DateTime.Now;
                return null;
            }
            try
            {
                _detector = new PersonDetector(model, _config.Study.PersonThreads);
                _detectorError = null;
            }
            catch (Exception ex)
            {
                _detectorError = ex.Message;
                _detectorFailAt = DateTime.Now;
            }
            return _detector;
        }
    }

    private static void SaveAnnotated(Bitmap bmp, List<PersonDetector.Detection> dets, string path)
    {
        using var mat = BitmapConverter.ToMat(bmp);
        foreach (var d in dets)
            Cv2.Rectangle(mat, new OpenCvSharp.Rect(d.Box.X, d.Box.Y, d.Box.Width, d.Box.Height),
                new Scalar(36, 70, 240), 2);
        Cv2.PutText(mat, $"person {dets.Count}", new OpenCvSharp.Point(10, 28),
            HersheyFonts.HersheySimplex, 0.8, new Scalar(36, 70, 240), 2);
        Cv2.ImWrite(path, mat, new ImageEncodingParam(ImwriteFlags.JpegQuality, 85));
    }

    public void Dispose()
    {
        try { _study.SessionFinalized -= OnSessionFinalized; } catch { }
        try { _cts?.Cancel(); } catch { }
        try { _worker?.Wait(1500); } catch { }
        try { _cts?.Dispose(); } catch { }
        try { _detector?.Dispose(); } catch { }
        _detector = null;
    }
}
