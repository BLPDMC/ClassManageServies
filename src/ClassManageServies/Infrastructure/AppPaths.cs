using ClassManageServies.Models;

namespace ClassManageServies.Infrastructure;

/// <summary>统一管理数据目录结构。所有图片、音频、视频与人物归档统一放在数据根目录的 rec 下。</summary>
public sealed class AppPaths
{
    public string Root { get; }
    /// <summary>所有产生的图片/音频/视频/人物归档总目录。</summary>
    public string Rec { get; }

    public string Captures => Path.Combine(Rec, "captures");
    public string CameraPhotos => Path.Combine(Captures, "camera");
    public string Screenshots => Path.Combine(Captures, "screens");
    public string Recordings => Path.Combine(Rec, "recordings");
    /// <summary>随机点名：现场照片、选中人物局部图。</summary>
    public string RollCall => Path.Combine(Rec, "rollcall");

    /// <summary>人物分析归档：rec/person 下分录制帧、视频片段、摄像头照片。</summary>
    public string PersonArchive => Path.Combine(Rec, "person");
    public string PersonRecording => Path.Combine(PersonArchive, "recording");
    public string PersonCamera => Path.Combine(PersonArchive, "camera");
    public string PersonScanState => Path.Combine(PersonArchive, "camera-scanned.json");

    public string Exports => Path.Combine(Root, "exports");
    public string Logs => Path.Combine(Root, "logs");

    public string CapturesIndex => Path.Combine(Captures, "index.json");
    /// <summary>全量进程时间线（JSONL 追加写，性能好、崩溃安全）。</summary>
    public string TimelineLog => Path.Combine(Root, "timeline.jsonl");
    public string TimelineLogRotated => Path.Combine(Root, "timeline.old.jsonl");
    public string RulesFile => Path.Combine(Root, "process-rules.json");
    public string SessionsFile => Path.Combine(Root, "study-sessions.json");
    /// <summary>桌面快捷方式监控记录（JSONL 追加写）。</summary>
    public string ShortcutLog => Path.Combine(Rec, "shortcuts.jsonl");
    public string ConfigFile => Path.Combine(AppContext.BaseDirectory, "config.json");

    public AppPaths(AppConfig config)
    {
        var custom = (config.General.DataRoot ?? "").Trim();
        Root = string.IsNullOrWhiteSpace(custom)
            ? Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar)
            : Environment.ExpandEnvironmentVariables(custom);
        Rec = Path.Combine(Root, "rec");

        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Rec);

        // 兼容旧版本目录：把旧的 captures / recordings 整体迁移到 rec 下（同名目录已存在时跳过）
        TryMoveLegacy(Path.Combine(Root, "captures"), Captures);
        TryMoveLegacy(Path.Combine(Root, "recordings"), Recordings);

        foreach (var dir in new[]
                 {
                     Captures, CameraPhotos, Screenshots, Recordings, RollCall,
                     PersonArchive, PersonRecording, PersonCamera, Exports, Logs
                 })
            Directory.CreateDirectory(dir);
    }

    private static void TryMoveLegacy(string legacy, string target)
    {
        try
        {
            if (!Directory.Exists(legacy) || Directory.Exists(target)) return;
            Directory.Move(legacy, target);
        }
        catch { /* 迁移失败不影响启动，新数据仍写入 rec */ }
    }

    /// <summary>相对路径解析：优先按数据根目录解析，找不到时回退到 rec 目录（兼容旧索引里的相对路径）。</summary>
    public string ResolveRelative(string relative)
    {
        var rel = relative.Replace('/', Path.DirectorySeparatorChar);
        var direct = Path.Combine(Root, rel);
        if (File.Exists(direct) || Directory.Exists(direct)) return direct;
        var underRec = Path.Combine(Rec, rel);
        if (File.Exists(underRec) || Directory.Exists(underRec)) return underRec;
        return direct;
    }
}
