using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;
using OpenCvSharp;

namespace ClassManageServies.Services;

/// <summary>
/// 自习课监控：
/// - 开启/关闭均需口令（开启时设置临时口令，PBKDF2 加盐存储，不落明文）；
/// - 采集摄像头画面（OpenCV）+ 麦克风音频（ffmpeg dshow），原始帧经管道送入 ffmpeg 编码，
///   按 10 分钟自动分段存为 seg_000.mp4 ...；同时保留最新帧供界面预览；
/// - 停止后后台任务把分段无损拼接为 merged.mp4，提取音轨 audio.m4a；
/// - 以可配置的 dB 阈值为基准分析音轨 RMS，统计超限次数、峰值与平均音量；
/// - 所有 ffmpeg 调用带超时与错误捕获，失败时保留分段并记录原因。
/// </summary>
public sealed class StudyRecordingService : IDisposable
{
    private const string MergedName = "merged.mp4";
    private const string AudioName = "audio.m4a";
    private const string ListName = "concat.txt";
    private const int AudioEventCap = 300;
    private static readonly Regex IdRegex = new("^[0-9]{8}_[0-9]{6}_[a-f0-9]{8}$", RegexOptions.Compiled);

    private readonly AppConfig _config;
    private readonly AppPaths _paths;
    private readonly object _lock = new();

    private readonly List<StudySession> _sessions = new();
    private readonly HashSet<string> _finalizing = new();
    private readonly StringBuilder _stderrTail = new();

    private Process? _ffmpeg;
    private StreamWriter? _ffmpegLog;
    private StudySession? _current;
    private bool _stopRequested;
    private string _cachedAudioDevice = "";
    private bool _audioDeviceResolved;
    private string? _cachedFfmpegPath;

    // 摄像头采集与预览
    private VideoCapture? _capture;
    private Stream? _ffmpegInput;
    private CancellationTokenSource? _captureCts;
    private Task? _captureTask;
    private string? _captureError;
    private readonly object _frameLock = new();
    private byte[]? _latestFrame;
    private int _latestWidth;
    private int _latestHeight;
    private int _latestStride;

    public event Action<bool>? RecordingStateChanged;
    /// <summary>录制后期处理（拼接/音轨/统计）完成后触发，携带会话快照。</summary>
    public event Action<StudySession>? SessionFinalized;

    public bool IsRecording => _current is { IsRecording: true };
    public StudySession? Current => _current;

    public StudyRecordingService(AppConfig config, AppPaths paths)
    {
        _config = config;
        _paths = paths;

        var stored = JsonStore.Load(_paths.SessionsFile, () => new List<StudySession>());
        foreach (var s in stored)
        {
            // 上次进程异常退出时遗留的录制状态，标记为中断
            if (s.State == StudyState.Recording || s.State == StudyState.Finalizing)
            {
                s.State = StudyState.Interrupted;
                s.IsRecording = false;
                s.StoppedAt ??= DateTime.Now;
                s.Error ??= "程序在录制/合并过程中被中断";
            }
            _sessions.Add(s);
        }
        if (stored.Any(s => s.State == StudyState.Interrupted))
            PersistSessions();
    }

    // ---------- 开启 ----------

    public (bool ok, string msg, StudySession? session) Start(string password)
    {
        password ??= "";
        var min = Math.Max(4, _config.Study.PasswordMinLength);
        if (password.Length < min) return (false, $"口令至少 {min} 位", null);
        if (password.Length > 64) return (false, "口令过长（最多 64 位）", null);

        lock (_lock)
        {
            if (IsRecording) return (false, "已在录制中", null);
            if (_finalizing.Count > 0) return (false, "上一段录制仍在合并处理中，请稍候", null);

            var ffmpeg = FfmpegTools.ResolvePath(_config.Study.FfmpegPath);
            if (ffmpeg is null) return (false, "未找到 ffmpeg，无法录制（请确认 tools/ffmpeg.exe 存在）", null);
            _cachedFfmpegPath = ffmpeg;

            string? audioDevice = null;
            if (_config.Study.RecordMicrophone)
            {
                audioDevice = ResolveAudioDevice(ffmpeg);
            }
            var audioNote = _config.Study.RecordMicrophone && audioDevice is null
                ? "未检测到麦克风，将录制无声视频"
                : "";

            var camW = Math.Clamp(_config.Capture.CameraWidth, 160, 3840) & ~1;
            var camH = Math.Clamp(_config.Capture.CameraHeight, 120, 2160) & ~1;
            var recFps = Math.Clamp(_config.Study.OutputFps, 5, 30);
            VideoCapture? capture = null;

            try
            {
                capture = OpenCameraCapture(camW, camH, recFps);
                if (capture is null)
                    return (false, "无法打开摄像头，请检查摄像头连接及设置中的摄像头编号", null);

                var now = DateTime.Now;
                var id = $"{now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..8]}";
                var dir = Path.Combine(_paths.Recordings, id);
                Directory.CreateDirectory(dir);

                var session = new StudySession
                {
                    Id = id,
                    StartedAt = now,
                    IsRecording = true,
                    State = StudyState.Recording,
                    PasswordHash = PasswordGate.Hash(password, out var salt),
                    Salt = salt,
                    SegmentSeconds = SegmentSeconds,
                    AudioThresholdDb = _config.Study.AudioThresholdDb,
                    Folder = Path.GetRelativePath(_paths.Root, dir).Replace('\\', '/')
                };

                var args = BuildSegmentArgs(audioDevice, dir, camW, camH, recFps);
                var psi = new ProcessStartInfo(ffmpeg)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = false,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = dir
                };
                foreach (var a in args) psi.ArgumentList.Add(a);

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                _stderrTail.Clear();
                _ffmpegLog = new StreamWriter(new FileStream(Path.Combine(dir, "ffmpeg.log"),
                    FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is null) return;
                    try { _ffmpegLog?.WriteLine(e.Data); } catch { }
                    if (_stderrTail.Length < 8000)
                        _stderrTail.AppendLine(e.Data);
                };
                proc.Exited += (_, _) => OnFfmpegExited(id);

                if (!proc.Start())
                    throw new InvalidOperationException("ffmpeg 启动失败");
                proc.BeginErrorReadLine();

                _ffmpeg = proc;
                _current = session;
                _stopRequested = false;
                _sessions.Add(session);
                PersistSessions();

                // 原始摄像头帧通过标准输入管道送入 ffmpeg（同时保留最新帧用于界面预览）
                _ffmpegInput = proc.StandardInput.BaseStream;
                _capture = capture;
                capture = null; // 由采集循环负责释放
                _captureError = null;
                var cts = new CancellationTokenSource();
                _captureCts = cts;
                var stdin = _ffmpegInput;
                _captureTask = Task.Factory.StartNew(
                    () => CaptureLoop(stdin, cts.Token, camW, camH, recFps),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                RecordingStateChanged?.Invoke(true);
                return (true, string.IsNullOrEmpty(audioNote) ? "录制已开始" : "录制已开始（" + audioNote + "）", session.Clone());
            }
            catch (Exception ex)
            {
                try { capture?.Release(); capture?.Dispose(); } catch { }
                try { _capture?.Release(); _capture?.Dispose(); } catch { }
                _capture = null;
                try { _captureCts?.Cancel(); } catch { }
                try { _ffmpegInput?.Dispose(); } catch { }
                _ffmpegInput = null;
                try { _ffmpeg?.Kill(true); } catch { }
                _ffmpeg?.Dispose();
                _ffmpeg = null;
                try { _ffmpegLog?.Dispose(); } catch { }
                _ffmpegLog = null;
                return (false, "启动录制失败：" + ex.Message, null);
            }
        }
    }

    private int SegmentSeconds
    {
        get
        {
            var minutes = Math.Clamp(_config.Study.SegmentMinutes, 1, 120);
            return minutes * 60;
        }
    }

    private string? ResolveAudioDevice(string ffmpeg)
    {
        var configured = (_config.Study.AudioDevice ?? "").Trim();
        if (configured.Length > 0) return configured;

        if (_audioDeviceResolved && _cachedFfmpegPath == ffmpeg)
            return _cachedAudioDevice.Length > 0 ? _cachedAudioDevice : null;

        _cachedAudioDevice = FfmpegTools.FindAudioDevice(ffmpeg) ?? "";
        _audioDeviceResolved = true;
        _cachedFfmpegPath = ffmpeg;
        return _cachedAudioDevice.Length > 0 ? _cachedAudioDevice : null;
    }

    private VideoCapture? OpenCameraCapture(int width, int height, int fps)
    {
        VideoCapture? cap = null;
        try
        {
            // 优先 DirectShow（Windows 摄像头兼容性好），失败再尝试系统默认后端
            cap = new VideoCapture(_config.Capture.CameraIndex, VideoCaptureAPIs.DSHOW);
            if (!cap.IsOpened())
            {
                try { cap.Dispose(); } catch { }
                cap = new VideoCapture(_config.Capture.CameraIndex);
            }
            if (!cap.IsOpened())
            {
                try { cap.Dispose(); } catch { }
                return null;
            }
            cap.Set(VideoCaptureProperties.FrameWidth, width);
            cap.Set(VideoCaptureProperties.FrameHeight, height);
            cap.Set(VideoCaptureProperties.Fps, fps);
            // 预热读取一帧，确认设备确实可用
            using var probe = new Mat();
            if (!cap.Read(probe) || probe.Empty())
            {
                try { cap.Release(); cap.Dispose(); } catch { }
                return null;
            }
            return cap;
        }
        catch
        {
            try { cap?.Release(); cap?.Dispose(); } catch { }
            return null;
        }
    }

    private List<string> BuildSegmentArgs(string? audioDevice, string dir, int camW, int camH, int fps)
    {
        var seg = SegmentSeconds;
        var pattern = Path.Combine(dir, "seg_%03d.mp4");

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "warning", "-y", "-nostats"
        };

        // 视频输入：摄像头原始帧（C# 采集后通过标准输入管道送入，BGR24）
        args.AddRange(new[]
        {
            "-thread_queue_size", "256",
            "-f", "rawvideo", "-pix_fmt", "bgr24",
            "-s", $"{camW}x{camH}",
            "-framerate", fps.ToString(CultureInfo.InvariantCulture),
            "-i", "pipe:0"
        });

        // 音频输入：dshow 麦克风（独立输入，与摄像头画面解耦）
        if (audioDevice is not null)
        {
            args.AddRange(new[] { "-thread_queue_size", "512", "-f", "dshow", "-i", "audio=" + audioDevice });
        }

        // 可选输出分辨率：按比例缩放并补黑边，宽高保证偶数（H.264/yuv420p 要求）
        var ow = _config.Study.OutputWidth;
        var oh = _config.Study.OutputHeight;
        if (ow > 0 && oh > 0)
        {
            ow = Math.Clamp(ow - (ow % 2), 160, 7680);
            oh = Math.Clamp(oh - (oh % 2), 120, 4320);
            args.AddRange(new[]
            {
                "-vf",
                $"scale={ow}:{oh}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={ow}:{oh}:(ow-iw)/2:(oh-ih)/2:color=black"
            });
        }

        // 低开销编码：ultrafast + 限 2 线程，适配老 CPU / 核显机器
        args.AddRange(new[]
        {
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "27", "-pix_fmt", "yuv420p",
            "-threads", "2",
            "-r", fps.ToString(CultureInfo.InvariantCulture),
            "-force_key_frames", $"expr:gte(t,n_forced*{seg})"
        });

        if (audioDevice is not null)
        {
            args.AddRange(new[] { "-c:a", "aac", "-b:a", "96k", "-ar", "44100", "-ac", "1" });
        }

        args.AddRange(new[]
        {
            "-f", "segment", "-segment_format", "mp4",
            "-segment_time", seg.ToString(CultureInfo.InvariantCulture),
            "-reset_timestamps", "1",
            pattern
        });
        return args;
    }

    /// <summary>摄像头采集循环：逐帧读取 → 更新预览缓冲 → 写入 ffmpeg 标准输入。</summary>
    private void CaptureLoop(Stream stdin, CancellationToken token, int width, int height, int fps)
    {
        using var frame = new Mat();
        using var resized = new Mat();
        using var converted = new Mat();
        var buffer = new byte[width * height * 3];
        var sw = Stopwatch.StartNew();
        long frames = 0;
        var failures = 0;

        try
        {
            while (!token.IsCancellationRequested)
            {
                var cap = _capture;
                if (cap is null) break;

                if (!cap.Read(frame) || frame.Empty())
                {
                    failures++;
                    if (failures > 120) { _captureError = "摄像头读取失败或设备被占用"; break; }
                    try { Thread.Sleep(10); } catch { break; }
                    continue;
                }
                failures = 0;

                Mat src = frame;
                if (src.Type() != MatType.CV_8UC3)
                {
                    Cv2.CvtColor(src, converted, src.Channels() == 4
                        ? ColorConversionCodes.BGRA2BGR
                        : ColorConversionCodes.GRAY2BGR);
                    src = converted;
                }
                if (src.Width != width || src.Height != height)
                {
                    Cv2.Resize(src, resized, new OpenCvSharp.Size(width, height));
                    src = resized;
                }

                CopyMatToBgr(src, buffer, width, height);

                lock (_frameLock)
                {
                    if (_latestFrame is null || _latestFrame.Length != buffer.Length)
                        _latestFrame = new byte[buffer.Length];
                    Buffer.BlockCopy(buffer, 0, _latestFrame, 0, buffer.Length);
                    _latestWidth = width;
                    _latestHeight = height;
                    _latestStride = width * 3;
                }

                if (!stdin.CanWrite) break;
                stdin.Write(buffer, 0, buffer.Length);
                stdin.Flush();

                frames++;
                var targetMs = frames * 1000.0 / fps;
                var elapsed = sw.Elapsed.TotalMilliseconds;
                if (elapsed < targetMs)
                {
                    var wait = (int)(targetMs - elapsed);
                    if (wait > 1)
                    {
                        try { Task.Delay(wait, token).Wait(token); }
                        catch (OperationCanceledException) { break; }
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _captureError = "摄像头采集异常：" + ex.Message;
        }
        finally
        {
            try { stdin.Dispose(); } catch { }
            var cap = _capture;
            _capture = null;
            try { cap?.Release(); cap?.Dispose(); } catch { }
        }
    }

    private static void CopyMatToBgr(Mat src, byte[] dest, int width, int height)
    {
        var rowBytes = width * 3;
        var step = (int)src.Step();
        if (step == rowBytes)
        {
            Marshal.Copy(src.Data, dest, 0, rowBytes * height);
            return;
        }
        for (var y = 0; y < height; y++)
            Marshal.Copy(IntPtr.Add(src.Data, y * step), dest, y * rowBytes, rowBytes);
    }

    /// <summary>复制最新一帧到调用方缓冲（供界面预览或抓拍复用），无帧返回 false。</summary>
    public bool CopyPreviewFrame(PreviewFrame destination)
    {
        if (destination is null) return false;
        lock (_frameLock)
        {
            if (_latestFrame is null || _latestWidth <= 0 || _latestHeight <= 0) return false;
            var need = _latestFrame.Length;
            if (destination.Buffer.Length < need) destination.Buffer = new byte[need];
            Buffer.BlockCopy(_latestFrame, 0, destination.Buffer, 0, need);
            destination.Width = _latestWidth;
            destination.Height = _latestHeight;
            destination.Stride = _latestStride;
            return true;
        }
    }

    /// <summary>录制中把最新一帧转成 Bitmap（供摄像头拍照/人物分析复用，避免重复打开摄像头）。</summary>
    public Bitmap? TryGrabFrameBitmap()
    {
        byte[]? data;
        int w, h, stride;
        lock (_frameLock)
        {
            if (_latestFrame is null || _latestWidth <= 0 || _latestHeight <= 0) return null;
            data = new byte[_latestFrame.Length];
            Buffer.BlockCopy(_latestFrame, 0, data, 0, data.Length);
            w = _latestWidth;
            h = _latestHeight;
            stride = _latestStride;
        }
        try
        {
            var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var rect = new Rectangle(0, 0, w, h);
            var bd = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                var rowBytes = w * 3;
                var destStep = bd.Stride;
                for (var y = 0; y < h; y++)
                    Marshal.Copy(data, y * rowBytes, IntPtr.Add(bd.Scan0, y * destStep), rowBytes);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // ---------- 停止 ----------

    public (bool ok, string msg) Stop(string password)
    {
        password ??= "";
        Process? proc;
        StudySession? session;

        lock (_lock)
        {
            session = _current;
            if (session is null || !session.IsRecording) return (false, "当前没有录制任务");
            if (!PasswordGate.Verify(password, session.Salt, session.PasswordHash))
                return (false, "口令错误，无法停止录制");

            _stopRequested = true;
            proc = _ffmpeg;
        }

        // 优雅停止：停止采集、关闭管道，让 ffmpeg 收尾封装最后一段
        StopProcessGracefully(proc);
        CleanupCaptureState();

        lock (_lock)
        {
            try { _ffmpegLog?.Dispose(); } catch { }
            _ffmpegLog = null;
            proc?.Dispose();
            if (ReferenceEquals(_ffmpeg, proc)) _ffmpeg = null;

            if (session.State == StudyState.Recording)
            {
                session.StoppedAt = DateTime.Now;
                session.IsRecording = false;
                session.SegmentCount = CountSegments(session.Id);
                session.State = StudyState.Finalizing;
                PersistSessions();
            }

            StartFinalizeLocked(session);
            RecordingStateChanged?.Invoke(false);
        }

        return (true, "录制已停止，正在后台拼接视频、提取音轨并统计音量…");
    }

    private void StopProcessGracefully(Process? proc)
    {
        // 停止摄像头采集并关闭 ffmpeg 标准输入：ffmpeg 读到 EOF 会正常封装最后一段
        try { _captureCts?.Cancel(); } catch { }
        try { _ffmpegInput?.Dispose(); } catch { }
        try { _captureTask?.Wait(2500); } catch { }

        if (proc is null) return;
        try
        {
            if (proc.HasExited) return;
            if (!proc.WaitForExit(8000))
            {
                proc.Kill(true);
                proc.WaitForExit(3000);
            }
        }
        catch { /* 进程可能已退出 */ }
    }

    private void CleanupCaptureState()
    {
        try { _captureCts?.Cancel(); } catch { }
        try { _captureCts?.Dispose(); } catch { }
        _captureCts = null;
        try { _ffmpegInput?.Dispose(); } catch { }
        _ffmpegInput = null;
        _captureTask = null;
        try { _capture?.Release(); _capture?.Dispose(); } catch { }
        _capture = null;
        lock (_frameLock)
        {
            _latestFrame = null;
            _latestWidth = 0;
            _latestHeight = 0;
            _latestStride = 0;
        }
    }

    private void OnFfmpegExited(string sessionId)
    {
        StudySession? toFinalize = null;
        // 先让采集循环退出，避免继续写已经关闭的管道
        try { _captureCts?.Cancel(); } catch { }
        try { _ffmpegInput?.Dispose(); } catch { }
        lock (_lock)
        {
            if (_current is null || _current.Id != sessionId) return;
            if (_stopRequested || _current.State != StudyState.Recording) return;

            // ffmpeg 非预期退出（设备异常等）：先收尾，再尝试保留已录制的分段
            _current.IsRecording = false;
            _current.StoppedAt = DateTime.Now;
            _current.SegmentCount = CountSegments(sessionId);
            _current.Error = (_captureError ?? "录制进程异常退出：" + LastErrorLine());
            _current.State = _current.SegmentCount > 0 ? StudyState.Finalizing : StudyState.Failed;
            PersistSessions();
            if (_current.State == StudyState.Finalizing) toFinalize = _current;
            RecordingStateChanged?.Invoke(false);
        }

        if (toFinalize is not null)
        {
            lock (_lock) StartFinalizeLocked(toFinalize);
        }
    }

    private string LastErrorLine()
    {
        try
        {
            var lines = _stderrTail.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.Length == 0 ? "未知错误" : lines[^1];
        }
        catch { return "未知错误"; }
    }

    // ---------- 拼接 / 提取音轨 / 音量分析 ----------

    private void StartFinalizeLocked(StudySession session)
    {
        if (!_finalizing.Add(session.Id)) return;
        _ = Task.Run(() => FinalizeSession(session.Id));
    }

    private void FinalizeSession(string sessionId)
    {
        StudySession? session;
        lock (_lock) session = _sessions.FirstOrDefault(s => s.Id == sessionId);
        if (session is null) { lock (_lock) _finalizing.Remove(sessionId); return; }

        try
        {
            var dir = Path.Combine(_paths.Recordings, sessionId);
            var ffmpeg = _cachedFfmpegPath ?? FfmpegTools.ResolvePath(_config.Study.FfmpegPath);
            var segments = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "seg_*.mp4").OrderBy(f => f, StringComparer.Ordinal).ToList()
                : new List<string>();

            if (ffmpeg is null || segments.Count == 0)
            {
                lock (_lock)
                {
                    session.State = StudyState.Failed;
                    session.Error = ffmpeg is null ? "未找到 ffmpeg" : "没有生成任何视频分段（请检查摄像头设备与 ffmpeg.log）";
                    session.SegmentCount = segments.Count;
                    PersistSessions();
                    WriteSessionMeta(session);
                    _finalizing.Remove(sessionId);
                }
                return;
            }

            // 1) 拼接
            var listPath = Path.Combine(dir, ListName);
            var listSb = new StringBuilder();
            foreach (var seg in segments)
            {
                var name = Path.GetFileName(seg).Replace("'", "'\\''");
                listSb.Append("file '").Append(name).Append("'\n");
            }
            File.WriteAllText(listPath, listSb.ToString(), new UTF8Encoding(false));

            var mergedPath = Path.Combine(dir, MergedName);
            if (File.Exists(mergedPath)) File.Delete(mergedPath);

            var concat = FfmpegTools.Run(ffmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "concat", "-safe", "0", "-i", ListName,
                "-c", "copy", "-movflags", "+faststart", MergedName
            }, 30 * 60 * 1000, null, dir);

            if (concat.ExitCode != 0 || !File.Exists(mergedPath) || new FileInfo(mergedPath).Length < 1024)
            {
                // 无损拼接失败（编码参数不一致等）时回退为重新编码
                if (File.Exists(mergedPath)) { try { File.Delete(mergedPath); } catch { } }
                var reencode = FfmpegTools.Run(ffmpeg, new[]
                {
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-f", "concat", "-safe", "0", "-i", ListName,
                    "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", MergedName
                }, 2 * 60 * 60 * 1000, null, dir);

                if (reencode.ExitCode != 0 || !File.Exists(mergedPath) || new FileInfo(mergedPath).Length < 1024)
                {
                    var err = reencode.StdErr.Trim();
                    if (err.Length > 400) err = err[^400..];
                    lock (_lock)
                    {
                        session.State = StudyState.Failed;
                        session.Error = "分段拼接失败，分段文件已保留。" + (err.Length > 0 ? " " + err : "");
                        session.SegmentCount = segments.Count;
                        PersistSessions();
                        WriteSessionMeta(session);
                        _finalizing.Remove(sessionId);
                    }
                    return;
                }
            }

            var mergedRel = Path.GetRelativePath(_paths.Root, mergedPath).Replace('\\', '/');

            // 2) 提取音轨（优先直接拷贝 AAC 流，失败回退转码）
            string? audioRel = null;
            var audioPath = Path.Combine(dir, AudioName);
            if (_config.Study.ExtractAudio)
            {
                if (File.Exists(audioPath)) { try { File.Delete(audioPath); } catch { } }
                var ext = FfmpegTools.Run(ffmpeg, new[]
                {
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-i", MergedName, "-vn", "-c:a", "copy", AudioName
                }, 15 * 60 * 1000, null, dir);
                if (ext.ExitCode != 0 || !File.Exists(audioPath) || new FileInfo(audioPath).Length < 512)
                {
                    if (File.Exists(audioPath)) { try { File.Delete(audioPath); } catch { } }
                    var ext2 = FfmpegTools.Run(ffmpeg, new[]
                    {
                        "-hide_banner", "-loglevel", "error", "-y",
                        "-i", MergedName, "-vn", "-c:a", "aac", "-b:a", "160k", AudioName
                    }, 60 * 60 * 1000, null, dir);
                    if (ext2.ExitCode != 0 || !File.Exists(audioPath) || new FileInfo(audioPath).Length < 512)
                    {
                        // 无音轨（例如未连接麦克风）时不算失败，只是没有音频文件
                        if (File.Exists(audioPath)) { try { File.Delete(audioPath); } catch { } }
                    }
                }
                if (File.Exists(audioPath)) audioRel = Path.GetRelativePath(_paths.Root, audioPath).Replace('\\', '/');
            }

            // 3) 音量分析（1 秒一帧 RMS，超过阈值则计一次超限）
            var threshold = _config.Study.AudioThresholdDb;
            int exceedCount = 0;
            double? peakDb = null;
            double? avgDb = null;
            double durationSec = 0;
            var exceedEvents = new List<AudioExceedEvent>();

            var analyzeSource = audioPath;
            if (analyzeSource is not null && !File.Exists(analyzeSource)) analyzeSource = null;
            if (_config.Study.AnalyzeAudio && analyzeSource is not null)
            {
                AnalyzeAudio(ffmpeg, analyzeSource, dir, threshold, out exceedCount, out peakDb, out avgDb,
                    out durationSec, out exceedEvents);
            }

            // 4) 成功后按配置清理分段
            var keepSegments = _config.Study.KeepSegments;
            if (!keepSegments)
            {
                try
                {
                    foreach (var seg in segments) File.Delete(seg);
                    File.Delete(listPath);
                }
                catch { /* 清理失败不影响结果 */ }
            }

            StudySession? completed = null;
            lock (_lock)
            {
                session.State = StudyState.Completed;
                session.IsRecording = false;
                session.SegmentCount = segments.Count;
                session.SegmentSeconds = SegmentSeconds;
                session.OutputFile = mergedRel;
                session.AudioFile = audioRel;
                session.AudioThresholdDb = threshold;
                session.AudioExceedCount = exceedCount;
                session.AudioPeakDb = peakDb;
                session.AudioAvgDb = avgDb;
                session.AudioDurationSeconds = durationSec;
                session.AudioExceedEvents = exceedEvents;
                session.Error = null;
                PersistSessions();
                WriteSessionMeta(session);
                _finalizing.Remove(sessionId);
                completed = session.Clone();
            }
            if (completed is not null)
            {
                try { SessionFinalized?.Invoke(completed); } catch { /* 人物归档失败不影响录制结果 */ }
            }
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                try
                {
                    var s = _sessions.FirstOrDefault(x => x.Id == sessionId);
                    if (s is not null)
                    {
                        s.State = StudyState.Failed;
                        s.Error = "后期处理异常：" + ex.Message;
                        PersistSessions();
                    }
                }
                catch { }
                _finalizing.Remove(sessionId);
            }
        }
    }

    private static void AnalyzeAudio(string ffmpeg, string audioPath, string workDir, double thresholdDb,
        out int exceedCount, out double? peakDb, out double? avgDb, out double durationSec,
        out List<AudioExceedEvent> events)
    {
        exceedCount = 0;
        peakDb = null;
        avgDb = null;
        durationSec = 0;
        events = new List<AudioExceedEvent>();

        var values = new List<double>(); // 每秒一个 RMS；NaN 表示静音/无效帧
        var constFilter = "aresample=16000,aformat=channel_layouts=mono,asetnsamples=n=16000,"
                        + "astats=metadata=1:reset=1,"
                        + "ametadata=print:key=lavfi.astats.Overall.RMS_level:file=-";

        var r = FfmpegTools.Run(ffmpeg, new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostats",
            "-i", audioPath, "-vn", "-af", constFilter, "-f", "null", "-"
        }, 60 * 60 * 1000, line =>
        {
            const string prefix = "lavfi.astats.Overall.RMS_level=";
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) return;
            var raw = line[prefix.Length..].Trim();
            double v;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsInfinity(v) && !double.IsNaN(v))
                lock (values) values.Add(v);
            else
                lock (values) values.Add(double.NaN);
        }, workDir);

        if (r.TimedOut) return;

        double sum = 0;
        int valid = 0;
        bool inRun = false;
        double runStart = 0, runPeak = double.NegativeInfinity;
        int runFrames = 0;
        double maxOverall = double.NegativeInfinity;

        for (var i = 0; i < values.Count; i++)
        {
            var v = values[i];
            if (!double.IsNaN(v))
            {
                sum += v;
                valid++;
                if (v > maxOverall) maxOverall = v;
            }

            if (!double.IsNaN(v) && v > thresholdDb)
            {
                if (!inRun)
                {
                    inRun = true;
                    runStart = i;
                    runPeak = v;
                    runFrames = 0;
                }
                else if (v > runPeak) runPeak = v;
                runFrames++;
            }
            else if (inRun)
            {
                exceedCount++;
                if (events.Count < AudioEventCap)
                    events.Add(new AudioExceedEvent
                    {
                        OffsetSeconds = runStart,
                        DurationSeconds = runFrames,
                        PeakDb = Math.Round(runPeak, 2)
                    });
                inRun = false;
            }
        }
        if (inRun)
        {
            exceedCount++;
            if (events.Count < AudioEventCap)
                events.Add(new AudioExceedEvent
                {
                    OffsetSeconds = runStart,
                    DurationSeconds = runFrames,
                    PeakDb = Math.Round(runPeak, 2)
                });
        }

        durationSec = values.Count;
        peakDb = double.IsNegativeInfinity(maxOverall) ? null : Math.Round(maxOverall, 2);
        avgDb = valid > 0 ? Math.Round(sum / valid, 2) : null;
    }

    // ---------- 查询 ----------

    public IReadOnlyList<StudySession> GetSessions()
    {
        lock (_lock)
        {
            var list = _sessions.Select(s => s.Clone()).ToList();
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].State == StudyState.Recording)
                    list[i].SegmentCount = CountSegments(list[i].Id);
            }
            return list;
        }
    }

    public int CurrentSegmentCount()
    {
        lock (_lock)
        {
            return _current is { State: StudyState.Recording } s ? CountSegments(s.Id) : 0;
        }
    }

    private int CountSegments(string sessionId)
    {
        try
        {
            var dir = Path.Combine(_paths.Recordings, sessionId);
            return Directory.Exists(dir) ? Directory.GetFiles(dir, "seg_*.mp4").Length : 0;
        }
        catch { return 0; }
    }

    public bool TryGetSessionFolder(string sessionId, out string folder)
    {
        folder = "";
        sessionId ??= "";
        if (!IdRegex.IsMatch(sessionId)) return false;
        var dir = Path.Combine(_paths.Recordings, sessionId);
        if (!Directory.Exists(dir)) return false;
        folder = dir;
        return true;
    }

    private void PersistSessions()
    {
        try { JsonStore.Save(_paths.SessionsFile, _sessions); }
        catch { /* 忽略写失败 */ }
    }

    private void WriteSessionMeta(StudySession s)
    {
        try
        {
            var dir = Path.Combine(_paths.Recordings, s.Id);
            if (!Directory.Exists(dir)) return;
            var json = JsonSerializer.Serialize(s, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            File.WriteAllText(Path.Combine(dir, "session.json"), json);
        }
        catch { /* 忽略 */ }
    }

    public void Dispose()
    {
        Process? proc;
        StudySession? session;
        lock (_lock)
        {
            proc = _ffmpeg;
            session = _current;
            _stopRequested = true;
        }

        if (proc is not null && session is { IsRecording: true })
        {
            StopProcessGracefully(proc);
            CleanupCaptureState();
            lock (_lock)
            {
                session.IsRecording = false;
                session.StoppedAt = DateTime.Now;
                session.State = StudyState.Interrupted;
                session.SegmentCount = CountSegments(session.Id);
                session.Error = "程序退出时录制被中断";
                PersistSessions();
            }
        }

        lock (_lock)
        {
            try { _ffmpegLog?.Dispose(); } catch { }
            _ffmpegLog = null;
            try { proc?.Dispose(); } catch { }
            _ffmpeg = null;
        }
    }
}
