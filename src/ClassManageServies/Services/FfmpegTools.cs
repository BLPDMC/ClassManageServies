using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace ClassManageServies.Services;

/// <summary>ffmpeg 相关的公共工具：路径解析、设备枚举、带超时的进程执行。</summary>
public static class FfmpegTools
{
    public sealed record RunResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

    public static string? ResolvePath(string configured)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var path = Path.IsPathRooted(configured)
                    ? configured
                    : Path.Combine(AppContext.BaseDirectory, configured);
                if (File.Exists(path)) return path;
            }

            var envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
                var bare = Path.Combine(dir, "ffmpeg");
                if (File.Exists(bare)) return bare;
            }
        }
        catch { /* 忽略 */ }
        return null;
    }

    private static readonly Regex AudioDeviceRegex =
        new("\"([^\"]+)\"\\s*\\(audio\\)", RegexOptions.Compiled);
    private static readonly Regex VideoDeviceRegex =
        new("\"([^\"]+)\"\\s*\\(video\\)", RegexOptions.Compiled);

    /// <summary>枚举 dshow 音频输入设备，返回第一个可用设备名；失败返回 null。</summary>
    public static string? FindAudioDevice(string ffmpeg, int timeoutMs = 8000)
    {
        try
        {
            var r = Run(ffmpeg, new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }, timeoutMs);
            var text = r.StdErr + "\n" + r.StdOut;
            var m = AudioDeviceRegex.Match(text);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>枚举 dshow 视频输入设备名（摄像头），失败返回空列表。</summary>
    public static List<string> ListVideoDevices(string ffmpeg, int timeoutMs = 8000)
    {
        var list = new List<string>();
        try
        {
            var r = Run(ffmpeg, new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }, timeoutMs);
            var text = r.StdErr + "\n" + r.StdOut;
            foreach (Match m in VideoDeviceRegex.Matches(text))
            {
                var name = m.Groups[1].Value;
                if (name.Length > 0 && !list.Contains(name)) list.Add(name);
            }
        }
        catch { /* 忽略 */ }
        return list;
    }

    /// <summary>执行 ffmpeg 并收集输出，带超时保护（超时则杀死进程）。</summary>
    public static RunResult Run(string exe, IEnumerable<string> args, int timeoutMs,
        Action<string>? onStdOutLine = null, string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var outLock = new object();

        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (outLock) { if (stdout.Length < 200_000) stdout.AppendLine(e.Data); }
            try { onStdOutLine?.Invoke(e.Data); } catch { }
        };
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (outLock) { if (stderr.Length < 200_000) stderr.AppendLine(e.Data); }
        };

        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        var timedOut = false;
        if (!p.WaitForExit(timeoutMs))
        {
            timedOut = true;
            try { p.Kill(true); } catch { }
            try { p.WaitForExit(2000); } catch { }
        }
        else
        {
            p.WaitForExit(); // 等待异步输出流刷完
        }

        lock (outLock)
        {
            return new RunResult(timedOut ? -1 : p.ExitCode, stdout.ToString(), stderr.ToString(), timedOut);
        }
    }
}
