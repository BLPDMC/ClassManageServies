using System.Text.Json.Serialization;

namespace ClassManageServies.Models;

/// <summary>应用配置（对应 config.json）。</summary>
public sealed class AppConfig
{
    public GeneralOptions General { get; set; } = new();
    public CaptureOptions Capture { get; set; } = new();
    public ProcessMonitorOptions ProcessMonitor { get; set; } = new();
    public GuardOptions Guard { get; set; } = new();
    public StudyOptions Study { get; set; } = new();
}

public sealed class GeneralOptions
{
    /// <summary>数据根目录，留空则使用程序所在目录（便携式，数据全部写到程序根目录）。</summary>
    public string DataRoot { get; set; } = "";
    public string Language { get; set; } = "zh-CN";
    /// <summary>程序启动后是否自动运行指定程序。</summary>
    public bool AutoStartProgram { get; set; }
    /// <summary>程序启动后自动运行的程序路径（可执行文件 / 快捷方式）。</summary>
    public string StartProgramPath { get; set; } = "";
}

public sealed class CaptureOptions
{
    public int IntervalMinutes { get; set; } = 5;
    public bool CaptureOnForegroundChange { get; set; } = true;
    public int ForegroundDebounceMs { get; set; } = 1500;
    /// <summary>两次抓拍最小间隔，防止界面频繁变化导致刷屏。</summary>
    public int MinIntervalSeconds { get; set; } = 20;
    public int JpegQuality { get; set; } = 82;
    public bool CameraEnabled { get; set; } = true;
    public int CameraIndex { get; set; } = 0;
    public bool CameraPhotoOnCapture { get; set; } = true;
    public int CameraWidth { get; set; } = 1280;
    public int CameraHeight { get; set; } = 720;
}

public sealed class ProcessMonitorOptions
{
    public int PollIntervalMs { get; set; } = 1000;
    /// <summary>启动时是否把已在运行的进程补记为"启动"事件（默认仅作为基线，不刷屏）。</summary>
    public bool RecordExistingOnStart { get; set; }
    /// <summary>受保护进程被结束后是否自动重新拉起。</summary>
    public bool AutoRestartProtected { get; set; } = true;
    public int ProtectRestartThrottleSeconds { get; set; } = 5;
}

public sealed class GuardOptions
{
    public bool WatchdogEnabled { get; set; } = true;
    public int WatchdogHeartbeatSeconds { get; set; } = 5;
    public bool PreventExitWithoutPassword { get; set; } = true;
}

public sealed class StudyOptions
{
    /// <summary>历史字段，保留兼容；录制源固定为摄像头。</summary>
    public bool RecordScreen { get; set; } = true;
    public bool RecordMicrophone { get; set; } = true;
    public string FfmpegPath { get; set; } = "tools/ffmpeg.exe";
    public int OutputFps { get; set; } = 30;
    /// <summary>录制输出分辨率宽（0 表示跟随摄像头原始分辨率）。</summary>
    public int OutputWidth { get; set; }
    /// <summary>录制输出分辨率高（0 表示跟随摄像头原始分辨率）。</summary>
    public int OutputHeight { get; set; }
    /// <summary>自习录制时界面"实时画面"的监看帧率（1~30），仅影响预览，不影响录制帧率。</summary>
    public int PreviewFps { get; set; } = 20;
    public int PasswordMinLength { get; set; } = 4;
    /// <summary>分段时长（分钟），每段独立存储为 mp4，停止后自动拼接。</summary>
    public int SegmentMinutes { get; set; } = 10;
    /// <summary>音量阈值（dBFS），音频 RMS 超过该值计为一次超限。</summary>
    public double AudioThresholdDb { get; set; } = -40;
    public bool ExtractAudio { get; set; } = true;
    public bool AnalyzeAudio { get; set; } = true;
    /// <summary>拼接成功后是否保留 10 分钟分段文件。</summary>
    public bool KeepSegments { get; set; }
    /// <summary>dshow 音频设备名，留空自动枚举第一个音频输入设备。</summary>
    public string AudioDevice { get; set; } = "";

    // ---------- 人物分析（默认关闭；仅开启后在自习录制中低频率采样 + 空闲时分析摄像头照片） ----------
    /// <summary>人物分析开关，默认关闭。关闭时不加载模型、不启动分析线程。</summary>
    public bool PersonAnalysis { get; set; }
    /// <summary>人物检测模型（NanoDet-Plus 416 ONNX，相对程序目录）。</summary>
    public string PersonModelPath { get; set; } = "tools/models/nanodet.onnx";
    /// <summary>录制中人物检测采样间隔（秒），越小越灵敏、开销越高，建议 5~15。</summary>
    public int PersonSampleSeconds { get; set; } = 5;
    /// <summary>人物置信度阈值（0.05~0.95）。</summary>
    public double PersonConfidence { get; set; } = 0.35;
    /// <summary>推理线程数（默认 1，尽量不干扰录制与界面）。</summary>
    public int PersonThreads { get; set; } = 1;
    /// <summary>空闲时是否分析抓拍产生的摄像头照片。</summary>
    public bool PersonIdleScan { get; set; } = true;
}

/// <summary>一次抓拍/拍照的记录。</summary>
public sealed class CaptureRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Timestamp { get; set; } = DateTime.Now;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CaptureTrigger Trigger { get; set; }
    public string? ScreenImage { get; set; }
    public string? CameraImage { get; set; }
    public string? ForegroundTitle { get; set; }
    public string? ForegroundProcess { get; set; }
}

public enum CaptureTrigger
{
    Timer,
    ForegroundChange,
    Manual
}

/// <summary>进程时间线事件（覆盖全部进程的启动/退出）。</summary>
public sealed class ProcessTimelineEvent
{
    public long Id { get; set; }
    public string ProcessName { get; set; } = "";
    public int Pid { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ProcessEventType EventType { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.Now;
    /// <summary>是否为受保护进程（防关闭）。</summary>
    public bool Protected { get; set; }
}

public enum ProcessEventType
{
    Started,
    Stopped,
    Restarted
}

/// <summary>受保护进程规则。</summary>
public sealed class ProcessWatchRule
{
    public string ProcessName { get; set; } = "";
    public bool Protect { get; set; }
    public string? StartArgument { get; set; }
}

public static class StudyState
{
    public const string Recording = "Recording";
    public const string Finalizing = "Finalizing";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Interrupted = "Interrupted";
}

/// <summary>音量超限事件（超过阈值的连续时间段）。</summary>
public sealed class AudioExceedEvent
{
    public double OffsetSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public double PeakDb { get; set; }
}

/// <summary>自习课录制会话。</summary>
public sealed class StudySession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime StartedAt { get; set; }
    public DateTime? StoppedAt { get; set; }
    /// <summary>合并后的视频相对路径（相对数据根目录）。</summary>
    public string? OutputFile { get; set; }
    public string? AudioFile { get; set; }
    public bool IsRecording { get; set; }
    public string State { get; set; } = StudyState.Completed;
    public string PasswordHash { get; set; } = "";
    public string Salt { get; set; } = "";
    public int SegmentCount { get; set; }
    public int SegmentSeconds { get; set; }
    public double AudioThresholdDb { get; set; } = -40;
    public int AudioExceedCount { get; set; }
    public double? AudioPeakDb { get; set; }
    public double? AudioAvgDb { get; set; }
    public double AudioDurationSeconds { get; set; }
    public List<AudioExceedEvent> AudioExceedEvents { get; set; } = new();
    public string? Error { get; set; }
    public string? Folder { get; set; }

    public StudySession Clone() => new()
    {
        Id = Id,
        StartedAt = StartedAt,
        StoppedAt = StoppedAt,
        OutputFile = OutputFile,
        AudioFile = AudioFile,
        IsRecording = IsRecording,
        State = State,
        PasswordHash = PasswordHash,
        Salt = Salt,
        SegmentCount = SegmentCount,
        SegmentSeconds = SegmentSeconds,
        AudioThresholdDb = AudioThresholdDb,
        AudioExceedCount = AudioExceedCount,
        AudioPeakDb = AudioPeakDb,
        AudioAvgDb = AudioAvgDb,
        AudioDurationSeconds = AudioDurationSeconds,
        AudioExceedEvents = AudioExceedEvents.Select(e => new AudioExceedEvent
        {
            OffsetSeconds = e.OffsetSeconds,
            DurationSeconds = e.DurationSeconds,
            PeakDb = e.PeakDb
        }).ToList(),
        Error = Error,
        Folder = Folder
    };
}

/// <summary>前端通过 JS Bridge 调用后返回给 UI 的统一结果封装。</summary>
public sealed class BridgeResult<T>
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public T? Data { get; set; }
    public static BridgeResult<T> Success(T data, string msg = "") => new() { Ok = true, Data = data, Message = msg };
    public static BridgeResult<T> Fail(string msg) => new() { Ok = false, Message = msg };
}

public sealed class BridgeResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public static BridgeResult Success(string msg = "") => new() { Ok = true, Message = msg };
    public static BridgeResult Fail(string msg) => new() { Ok = false, Message = msg };
}

/// <summary>实时状态（前端轮询用）。</summary>
public sealed class RuntimeStatus
{
    public bool IsRecording { get; set; }
    public string RecordingState { get; set; } = "Idle";
    public DateTime? RecordingStartedAt { get; set; }
    public int RecordingSegments { get; set; }
    public int RecordingSegmentSeconds { get; set; }
    public string ForegroundTitle { get; set; } = "";
    public int TotalCaptures { get; set; }
    public long TotalProcessEvents { get; set; }
    public int RunningProcesses { get; set; }
    public DateTime LastCaptureAt { get; set; }
    public string CameraStatus { get; set; } = "未检测";
    public string GuardStatus { get; set; } = "运行中";
    public double AudioThresholdDb { get; set; } = -40;
}
