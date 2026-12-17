using ClassManageServies.Infrastructure;
using ClassManageServies.Models;

namespace ClassManageServies.Services;

/// <summary>把抓拍、时间线、录制会话、视频与音轨直接流式写入 ZIP（不落临时目录，省磁盘）。</summary>
public sealed class ZipExportService
{
    private readonly AppConfig _config;
    private readonly AppPaths _paths;
    private readonly CaptureService _capture;
    private readonly ProcessTimelineService _timeline;

    public ZipExportService(AppConfig config, AppPaths paths, CaptureService capture, ProcessTimelineService timeline)
    {
        _config = config;
        _paths = paths;
        _capture = capture;
        _timeline = timeline;
    }

    /// <summary>导出证据数据，返回生成的 zip 文件路径。</summary>
    public string Export()
    {
        Directory.CreateDirectory(_paths.Exports);
        var name = $"ClassManage_export_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
        var zipPath = Path.Combine(_paths.Exports, name);
        var tmpZip = zipPath + ".tmp";

        try
        {
            using (var fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                // 轻量 JSON：正常压缩
                AddJson(zip, "captures.json", _capture.GetRecent(2000));
                AddJson(zip, "timeline.json", _timeline.GetTimeline(5000));
                AddJson(zip, "config.json", _config);

                AddFileIfExists(zip, _paths.CapturesIndex, "data/captures-index.json", fastDeflate: true);
                AddFileIfExists(zip, _paths.TimelineLog, "data/timeline.jsonl", fastDeflate: true);
                AddFileIfExists(zip, _paths.RulesFile, "data/process-rules.json", fastDeflate: true);
                AddFileIfExists(zip, _paths.SessionsFile, "data/study-sessions.json", fastDeflate: true);

                // 媒体文件：已压缩，直接存储（Level 0），速度快很多（与 rec 目录结构保持一致）
                AddDirectory(zip, _paths.Screenshots, "rec/screens", compress: false);
                AddDirectory(zip, _paths.CameraPhotos, "rec/camera", compress: false);
                AddDirectory(zip, _paths.Recordings, "rec/recordings", compress: false);
                AddDirectory(zip, _paths.PersonArchive, "rec/person", compress: false);
                AddDirectory(zip, _paths.RollCall, "rec/rollcall", compress: false);
            }

            File.Move(tmpZip, zipPath, overwrite: true);
            return zipPath;
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private static void AddJson<T>(System.IO.Compression.ZipArchive zip, string entryName, T value)
    {
        var entry = zip.CreateEntry(entryName, System.IO.Compression.CompressionLevel.Fastest);
        using var s = entry.Open();
        System.Text.Json.JsonSerializer.Serialize(s, value, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        });
    }

    private static void AddFileIfExists(System.IO.Compression.ZipArchive zip, string path, string entryName, bool fastDeflate)
    {
        if (!File.Exists(path)) return;
        try
        {
            var level = fastDeflate
                ? System.IO.Compression.CompressionLevel.Fastest
                : System.IO.Compression.CompressionLevel.NoCompression;
            var entry = zip.CreateEntry(entryName, level);
            using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = entry.Open();
            src.CopyTo(dst, 81920);
        }
        catch { /* 文件被占用等，跳过 */ }
    }

    private static void AddDirectory(System.IO.Compression.ZipArchive zip, string root, string entryPrefix, bool compress)
    {
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                var ext = Path.GetExtension(file).ToLowerInvariant();
                var isMedia = ext is ".jpg" or ".jpeg" or ".png" or ".mp4" or ".m4a" or ".mp3";
                var level = (compress && !isMedia)
                    ? System.IO.Compression.CompressionLevel.Fastest
                    : System.IO.Compression.CompressionLevel.NoCompression;

                var entry = zip.CreateEntry($"{entryPrefix}/{rel}", level);
                using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var dst = entry.Open();
                src.CopyTo(dst, 81920);
            }
            catch { /* 正在写入的文件跳过 */ }
        }
    }
}
