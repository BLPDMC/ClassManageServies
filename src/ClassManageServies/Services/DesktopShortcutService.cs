using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClassManageServies.Infrastructure;

namespace ClassManageServies.Services;

/// <summary>桌面快捷方式事件（新增/移除）。</summary>
public sealed class ShortcutEvent
{
    public DateTime Time { get; set; } = DateTime.Now;
    /// <summary>created / removed</summary>
    public string Kind { get; set; } = "created";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Target { get; set; } = "";
}

/// <summary>
/// 每 20 秒检查桌面（当前用户 + 公共桌面）快捷方式的新增与移除，追加记录到 rec/shortcuts.jsonl。
/// 首次扫描只作为基线，不把已有快捷方式记为新增；轻量轮询，仅枚举文件名，开销极小。
/// </summary>
public sealed class DesktopShortcutService : IDisposable
{
    public const int CheckIntervalSeconds = 20;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly AppPaths _paths;
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _known = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private bool _baselineDone;
    private DateTime _lastCheck = DateTime.MinValue;
    private int _sessionEvents;

    public DateTime LastCheck => _lastCheck;
    public int SessionEvents => Volatile.Read(ref _sessionEvents);
    public string Status => _lastCheck == DateTime.MinValue
        ? "尚未检查"
        : $"每 {CheckIntervalSeconds} 秒检查 · 最近 {_lastCheck:HH:mm:ss}";

    public DesktopShortcutService(AppPaths paths)
    {
        _paths = paths;
    }

    public void Start()
    {
        if (_worker is not null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _worker = Task.Factory.StartNew(() => Loop(token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void Loop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { Scan(); }
            catch { /* 扫描失败不影响主流程 */ }
            try { Task.Delay(TimeSpan.FromSeconds(CheckIntervalSeconds), token).Wait(token); }
            catch { break; }
        }
    }

    private void Scan()
    {
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in GetDesktopDirs())
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var ext = System.IO.Path.GetExtension(file);
                    if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) continue;
                    current[file] = System.IO.Path.GetFileName(file);
                }
            }
            catch { /* 单个桌面目录不可读跳过 */ }
        }

        List<ShortcutEvent> events = new();
        lock (_lock)
        {
            _lastCheck = DateTime.Now;
            if (!_baselineDone)
            {
                _baselineDone = true;
                _known.Clear();
                foreach (var kv in current) _known[kv.Key] = kv.Value;
                return;
            }

            foreach (var kv in current)
            {
                if (!_known.ContainsKey(kv.Key))
                {
                    events.Add(new ShortcutEvent
                    {
                        Time = DateTime.Now,
                        Kind = "created",
                        Name = System.IO.Path.GetFileName(kv.Key),
                        Path = kv.Key,
                        Target = ResolveTarget(kv.Key)
                    });
                    _known[kv.Key] = kv.Value;
                }
            }

            var removed = _known.Keys.Where(k => !current.ContainsKey(k)).ToList();
            foreach (var key in removed)
            {
                events.Add(new ShortcutEvent
                {
                    Time = DateTime.Now,
                    Kind = "removed",
                    Name = System.IO.Path.GetFileName(key),
                    Path = key
                });
                _known.Remove(key);
            }
        }

        if (events.Count == 0) return;
        Append(events);
        Interlocked.Add(ref _sessionEvents, events.Count);
    }

    private static IEnumerable<string> GetDesktopDirs()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
    }

    private void Append(List<ShortcutEvent> events)
    {
        try
        {
            Directory.CreateDirectory(_paths.Rec);
            // 简单轮转：超过 4MB 时改名备份
            try
            {
                if (File.Exists(_paths.ShortcutLog) && new FileInfo(_paths.ShortcutLog).Length > 4 * 1024 * 1024)
                    File.Move(_paths.ShortcutLog, _paths.ShortcutLog + ".old", overwrite: true);
            }
            catch { }

            var sb = new StringBuilder();
            foreach (var ev in events)
                sb.AppendLine(JsonSerializer.Serialize(ev, JsonOpts));
            File.AppendAllText(_paths.ShortcutLog, sb.ToString(), new UTF8Encoding(false));
        }
        catch { /* 写记录失败不影响运行 */ }
    }

    /// <summary>解析快捷方式目标路径（.lnk 通过 WScript.Shell；.url 读取 URL= 行）。失败返回空串。</summary>
    private static string ResolveTarget(string path)
    {
        try
        {
            var ext = System.IO.Path.GetExtension(path);
            if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var line in File.ReadLines(path))
                {
                    if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                        return line[4..].Trim();
                }
                return "";
            }

            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return "";
            var shell = Activator.CreateInstance(type);
            if (shell is null) return "";
            var shortcut = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
            if (shortcut is null) return "";
            var target = shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
            return target ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>读取最近的快捷方式事件（最新在前）。</summary>
    public List<ShortcutEvent> ReadRecent(int max = 200)
    {
        var list = new List<ShortcutEvent>();
        try
        {
            if (!File.Exists(_paths.ShortcutLog)) return list;
            var lines = File.ReadAllLines(_paths.ShortcutLog);
            for (var i = lines.Length - 1; i >= 0 && list.Count < max; i--)
            {
                var line = lines[i].Trim();
                if (line.Length == 0) continue;
                try
                {
                    var ev = JsonSerializer.Deserialize<ShortcutEvent>(line, JsonOpts);
                    if (ev is not null) list.Add(ev);
                }
                catch { /* 跳过坏行 */ }
            }
        }
        catch { /* 忽略 */ }
        return list;
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _worker?.Wait(800); } catch { }
        try { _cts?.Dispose(); } catch { }
    }
}
