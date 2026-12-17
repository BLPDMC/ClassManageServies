using System.IO;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;

namespace ClassManageServies.Services;

/// <summary>
/// 进程时间线服务：
/// - 每秒扫描系统全部进程，记录所有进程的启动 / 退出事件（不限定名单）；
/// - 事件以 JSONL 追加写盘（后台批量落盘 + 自动轮转），避免频繁全量重写造成的 IO 压力；
/// - 仅"受保护"规则会被自动拉起（防关闭），监控与记录本身不提供关闭入口；
/// - 内存保留最近 5000 条供界面查询，磁盘保留完整历史。
/// </summary>
public sealed class ProcessTimelineService : IDisposable
{
    private sealed class TrackedProcess
    {
        public string Name = "";
        public long StartTicks;
    }

    private static readonly JsonSerializerOptions FileJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private const int MemoryCap = 5000;
    private const long RotateBytes = 64L * 1024 * 1024;
    private const int TailBytes = 4 * 1024 * 1024;

    private readonly AppConfig _config;
    private readonly AppPaths _paths;

    private readonly object _eventLock = new();
    private readonly List<ProcessTimelineEvent> _events = new();
    private long _nextId = 1;
    private long _totalEvents;

    private readonly object _rulesLock = new();
    private List<ProcessWatchRule> _rules = new();
    private HashSet<string> _protected = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _protectedArgs = new(StringComparer.OrdinalIgnoreCase);

    private readonly Queue<string> _pendingLines = new();
    private readonly object _writeLock = new();
    private StreamWriter? _writer;
    private Task? _flushTask;

    private readonly Dictionary<int, TrackedProcess> _known = new();
    private readonly Dictionary<string, DateTime> _lastRelaunch = new(StringComparer.OrdinalIgnoreCase);
    private long _lastScanTicks;
    private volatile int _runningCount;

    private CancellationTokenSource? _cts;
    private Task? _pollTask;

    public event Action<ProcessTimelineEvent>? EventRecorded;
    public long TotalEvents => Interlocked.Read(ref _totalEvents);
    public int RunningProcesses => _runningCount;

    public ProcessTimelineService(AppConfig config, AppPaths paths)
    {
        _config = config;
        _paths = paths;

        LoadTailFromDisk();
        LoadRules();
    }

    // ---------- 持久化（JSONL） ----------

    private void LoadTailFromDisk()
    {
        try
        {
            if (!File.Exists(_paths.TimelineLog)) return;
            var info = new FileInfo(_paths.TimelineLog);
            if (info.Length > RotateBytes) RotateLog();

            using var fs = new FileStream(_paths.TimelineLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var start = Math.Max(0, fs.Length - TailBytes);
            fs.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);

            long firstId = 0;
            var skippedFirst = start == 0;
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (!skippedFirst) { skippedFirst = true; continue; } // 跳过可能被截断的首行
                if (line.Length == 0) continue;
                try
                {
                    var evt = JsonSerializer.Deserialize<ProcessTimelineEvent>(line, FileJson);
                    if (evt is null) continue;
                    if (firstId == 0) firstId = evt.Id;
                    _events.Add(evt);
                }
                catch { /* 跳过损坏行 */ }
            }

            if (_events.Count > MemoryCap)
                _events.RemoveRange(0, _events.Count - MemoryCap);

            // ID 在原始日志中单调递增，可用"首条ID + 文件行数"近似恢复总量
            var approxLines = _events.Count + (start > 0 ? 0 : 0);
            _nextId = (_events.Count > 0 ? _events[^1].Id : 0) + 1;
            _totalEvents = _events.Count > 0 ? _events.Count : 0;
            if (firstId > 1) _totalEvents += firstId - 1;
            _ = approxLines;
        }
        catch { /* 历史文件损坏时从空时间线开始，不影响运行 */ }
    }

    private void RotateLog()
    {
        try
        {
            if (File.Exists(_paths.TimelineLog))
                File.Move(_paths.TimelineLog, _paths.TimelineLogRotated, overwrite: true);
        }
        catch { /* 忽略 */ }
    }

    private void EnqueueLine(string line)
    {
        lock (_writeLock) _pendingLines.Enqueue(line);
    }

    private async Task FlushLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(2000, token); }
            catch (OperationCanceledException) { break; }
            FlushPending();
        }
        FlushPending();
    }

    private void FlushPending()
    {
        lock (_writeLock)
        {
            if (_pendingLines.Count == 0) return;
            try
            {
                _writer ??= OpenWriter();
                while (_pendingLines.Count > 0)
                    _writer.WriteLine(_pendingLines.Dequeue());
                _writer.Flush();
                if (_writer.BaseStream.Length > RotateBytes)
                {
                    _writer.Dispose();
                    _writer = null;
                    RotateLog();
                }
            }
            catch
            {
                // 写盘失败（磁盘满/权限）时丢弃本批，避免内存无限增长
                _pendingLines.Clear();
                try { _writer?.Dispose(); } catch { }
                _writer = null;
            }
        }
    }

    private StreamWriter OpenWriter()
    {
        try
        {
            var fs = new FileStream(_paths.TimelineLog, FileMode.Append, FileAccess.Write, FileShare.Read);
            return new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = false };
        }
        catch
        {
            var fs = new FileStream(_paths.TimelineLog, FileMode.Append, FileAccess.Write, FileShare.Read);
            return new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = false };
        }
    }

    // ---------- 规则（受保护进程） ----------

    private void LoadRules()
    {
        var loaded = JsonStore.Load(_paths.RulesFile, () => new List<ProcessWatchRule>());
        ApplyRules(loaded ?? new List<ProcessWatchRule>(), persist: false);
    }

    public IReadOnlyList<ProcessWatchRule> GetRules()
    {
        lock (_rulesLock) return _rules.Select(Clone).ToList();
    }

    public void SaveRules(List<ProcessWatchRule> rules)
    {
        ApplyRules(rules ?? new List<ProcessWatchRule>(), persist: true);
    }

    private void ApplyRules(List<ProcessWatchRule> rules, bool persist)
    {
        var clean = new List<ProcessWatchRule>();
        foreach (var r in rules)
        {
            var name = (r.ProcessName ?? "").Trim();
            if (name.Length == 0 || name.Length > 64) continue;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            clean.Add(new ProcessWatchRule
            {
                ProcessName = name,
                Protect = r.Protect,
                StartArgument = string.IsNullOrWhiteSpace(r.StartArgument) ? null : r.StartArgument.Trim()
            });
        }

        lock (_rulesLock)
        {
            _rules = clean;
            _protected = clean.Where(r => r.Protect)
                .Select(r => r.ProcessName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _protectedArgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in clean.Where(r => r.Protect))
                _protectedArgs[r.ProcessName] = r.StartArgument ?? "";
        }

        if (!persist) return;
        try { JsonStore.Save(_paths.RulesFile, clean); }
        catch { /* 忽略写失败 */ }
    }

    private static ProcessWatchRule Clone(ProcessWatchRule r) => new()
    {
        ProcessName = r.ProcessName,
        Protect = r.Protect,
        StartArgument = r.StartArgument
    };

    private bool IsProtected(string name)
    {
        lock (_rulesLock) return _protected.Contains(name);
    }

    private bool TryGetProtectedArgs(string name, out string args)
    {
        lock (_rulesLock) return _protectedArgs.TryGetValue(name, out args!);
    }

    // ---------- 扫描循环 ----------

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _flushTask = Task.Run(() => FlushLoopAsync(_cts.Token));
        _pollTask = Task.Run(() => PollAsync(_cts.Token));
    }

    private async Task PollAsync(CancellationToken token)
    {
        var baseline = true;
        while (!token.IsCancellationRequested)
        {
            try
            {
                ScanOnce(baseline && !_config.ProcessMonitor.RecordExistingOnStart);
                baseline = false;
            }
            catch { /* 单次扫描失败不影响循环 */ }

            try { await Task.Delay(Math.Max(500, _config.ProcessMonitor.PollIntervalMs), token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void ScanOnce(bool silentBaseline)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        if (nowTicks < _lastScanTicks) _lastScanTicks = 0; // 系统时间回拨保护
        _lastScanTicks = nowTicks;

        var current = new Dictionary<int, TrackedProcess>(256);
        Process[] procs;
        try { procs = Process.GetProcesses(); }
        catch { return; }

        foreach (var p in procs)
        {
            try
            {
                var name = p.ProcessName;
                if (string.IsNullOrEmpty(name)) continue;
                long ticks = 0;
                try { ticks = p.StartTime.Ticks; } catch { /* 系统进程可能拒绝访问 */ }
                current[p.Id] = new TrackedProcess { Name = name, StartTicks = ticks };
            }
            catch { /* 进程已退出或拒绝访问 */ }
            finally { try { p.Dispose(); } catch { } }
        }

        _runningCount = current.Count;

        var started = new List<(int Pid, TrackedProcess Proc)>();
        var stopped = new List<(int Pid, TrackedProcess Proc)>();
        var restartedPids = new HashSet<int>();

        // 新增 / PID 复用
        foreach (var (pid, cur) in current)
        {
            if (!_known.TryGetValue(pid, out var prev))
            {
                _known[pid] = cur;
                started.Add((pid, cur));
            }
            else if (!string.Equals(prev.Name, cur.Name, StringComparison.OrdinalIgnoreCase) ||
                     (prev.StartTicks != 0 && cur.StartTicks != 0 && prev.StartTicks != cur.StartTicks))
            {
                // PID 被系统复用：先记旧进程退出，再记新进程启动
                stopped.Add((pid, prev));
                _known[pid] = cur;
                started.Add((pid, cur));
                restartedPids.Add(pid);
            }
        }

        // 退出
        List<int>? exited = null;
        foreach (var pid in _known.Keys)
        {
            if (!current.ContainsKey(pid)) (exited ??= new List<int>()).Add(pid);
        }
        if (exited is not null)
        {
            foreach (var pid in exited)
            {
                var old = _known[pid];
                _known.Remove(pid);
                if (!restartedPids.Contains(pid)) stopped.Add((pid, old));
            }
        }

        if (silentBaseline) return;

        foreach (var (pid, proc) in stopped)
        {
            var prot = IsProtected(proc.Name);
            Record(proc.Name, pid, ProcessEventType.Stopped, prot);

            if (prot && _config.ProcessMonitor.AutoRestartProtected && TryRelaunch(proc.Name))
                Record(proc.Name, 0, ProcessEventType.Restarted, true);
        }

        foreach (var (pid, proc) in started)
            Record(proc.Name, pid, ProcessEventType.Started, IsProtected(proc.Name));
    }

    private bool TryRelaunch(string name)
    {
        // 防止拉起风暴：同名进程 5 秒内只尝试一次
        var throttle = Math.Max(1, _config.ProcessMonitor.ProtectRestartThrottleSeconds);
        if (_lastRelaunch.TryGetValue(name, out var last) &&
            (DateTime.UtcNow - last).TotalSeconds < throttle)
            return false;
        _lastRelaunch[name] = DateTime.UtcNow;

        try
        {
            if (!TryGetProtectedArgs(name, out var args)) return false;
            var psi = new ProcessStartInfo(name)
            {
                UseShellExecute = true,
                Arguments = args ?? ""
            };
            var p = Process.Start(psi);
            p?.Dispose();
            return p is not null;
        }
        catch
        {
            return false;
        }
    }

    private void Record(string name, int pid, ProcessEventType type, bool protectedProc)
    {
        var evt = new ProcessTimelineEvent
        {
            Id = 0,
            ProcessName = name,
            Pid = pid,
            EventType = type,
            Timestamp = DateTime.Now,
            Protected = protectedProc
        };

        string line;
        lock (_eventLock)
        {
            evt.Id = _nextId++;
            _events.Add(evt);
            if (_events.Count > MemoryCap)
                _events.RemoveRange(0, _events.Count - MemoryCap);
            _totalEvents++;
            line = JsonSerializer.Serialize(evt, FileJson);
        }

        EnqueueLine(line);
        try { EventRecorded?.Invoke(evt); } catch { }
    }

    // ---------- 查询接口 ----------

    public IReadOnlyList<ProcessTimelineEvent> Events
    {
        get { lock (_eventLock) return _events.ToList(); }
    }

    public IReadOnlyList<ProcessTimelineEvent> GetTimeline(int count = 300)
    {
        count = Math.Clamp(count, 1, MemoryCap);
        lock (_eventLock)
        {
            var n = Math.Min(count, _events.Count);
            var list = new List<ProcessTimelineEvent>(n);
            for (var i = _events.Count - 1; i >= _events.Count - n; i--)
                list.Add(_events[i]);
            return list;
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _pollTask?.Wait(800); } catch { }
        try { _flushTask?.Wait(1500); } catch { }
        FlushPending();
        lock (_writeLock)
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }
}
