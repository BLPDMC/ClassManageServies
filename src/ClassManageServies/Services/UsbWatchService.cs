using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace ClassManageServies.Services;

/// <summary>检测到的可移动磁盘（U 盘）信息。</summary>
public sealed class UsbDriveInfo
{
    /// <summary>盘符根路径，如 E:\ 。</summary>
    public string Root { get; init; } = "";
    /// <summary>盘符，如 E: 。</summary>
    public string Letter { get; init; } = "";
    /// <summary>卷标，可能为空。</summary>
    public string Label { get; init; } = "";
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }

    /// <summary>形如 "E:  UDISK (31.2 GB)" 的展示文本。</summary>
    public string DisplayName
    {
        get
        {
            var name = $"{Letter}";
            if (!string.IsNullOrWhiteSpace(Label)) name += $"  {Label}";
            if (TotalBytes > 0) name += $" ({FormatSize(TotalBytes)})";
            return name;
        }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "—";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} {units[i]}" : $"{v:0.#} {units[i]}";
    }
}

/// <summary>
/// 监听 U 盘/可移动磁盘插入：创建一个隐藏的顶层窗口接收 WM_DEVICECHANGE 广播，
/// 无需 WMI、无轮询、零常驻开销。检测到卷插入后解析盘符并读取卷标/容量，触发 <see cref="DriveInserted"/>。
/// </summary>
public sealed class UsbWatchService : IDisposable
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVTYP_VOLUME = 0x0002;
    private const int SW_HIDE = 0;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private HwndSource? _source;
    private bool _disposed;

    /// <summary>U 盘插入事件（在线程池线程触发，订阅方需自行切回 UI 线程）。</summary>
    public event Action<UsbDriveInfo>? DriveInserted;

    /// <summary>U 盘移除事件（参数为盘符，如 E:）。</summary>
    public event Action<string>? DriveRemoved;

    public void Start()
    {
        if (_disposed || _source is not null) return;
        try
        {
            // 普通顶层窗口（非 message-only），才能收到 WM_DEVICECHANGE 广播；样式为 0 保持不可见
            var p = new HwndSourceParameters("ClassManageServiesUsbWatch")
            {
                Width = 0,
                Height = 0,
                PositionX = 0,
                PositionY = 0,
                WindowStyle = 0,
                ExtendedWindowStyle = 0,
                ParentWindow = IntPtr.Zero
            };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
            try { ShowWindow(_source.Handle, SW_HIDE); } catch { /* 忽略 */ }
        }
        catch
        {
            _source = null;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_DEVICECHANGE || lParam == IntPtr.Zero) return IntPtr.Zero;

        try
        {
            var evt = wParam.ToInt32();
            // lParam 指向 DEV_BROADCAST_HDR / DEV_BROADCAST_VOLUME：
            // 偏移 0: dwSize, 4: dbcv_devicetype, 8: reserved, 12: dbcv_unitmask, 16: flags
            if (Marshal.ReadInt32(lParam, 0) < 16) return IntPtr.Zero;
            if (Marshal.ReadInt32(lParam, 4) != DBT_DEVTYP_VOLUME) return IntPtr.Zero;

            var mask = (uint)Marshal.ReadInt32(lParam, 12);
            if (evt == DBT_DEVICEARRIVAL)
            {
                for (var i = 0; i < 26; i++)
                {
                    if ((mask & (1u << i)) == 0) continue;
                    var letter = ((char)('A' + i)).ToString();
                    var root = $"{letter}:\\";
                    _ = Task.Run(() => ProbeAndNotify(letter, root));
                }
            }
            else if (evt == DBT_DEVICEREMOVECOMPLETE)
            {
                for (var i = 0; i < 26; i++)
                {
                    if ((mask & (1u << i)) == 0) continue;
                    var letter = (char)('A' + i);
                    try { DriveRemoved?.Invoke($"{letter}:"); } catch { /* 忽略 */ }
                }
            }
        }
        catch
        {
            // 消息体异常时忽略，不影响监听
        }
        return IntPtr.Zero;
    }

    /// <summary>等卷挂载就绪（插入瞬间可能尚未就绪）后读取卷标与容量，并触发事件。</summary>
    private void ProbeAndNotify(string letter, string root)
    {
        try
        {
            DriveType type = DriveType.Unknown;
            var info = new DriveInfo(root);
            for (var attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    type = info.DriveType;
                    if (info.IsReady) break;
                }
                catch { /* 尚未就绪 */ }
                Thread.Sleep(300);
            }

            // 只关心可移动盘与 USB 硬盘（排除光驱/网络盘/系统盘）
            if (type == DriveType.CDRom || type == DriveType.Network || type == DriveType.NoRootDirectory)
                return;
            var sysDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            if (string.Equals($"{letter}:", sysDrive, StringComparison.OrdinalIgnoreCase))
                return;

            string label = "";
            long total = 0, free = 0;
            try
            {
                info = new DriveInfo(root);
                if (info.IsReady)
                {
                    label = info.VolumeLabel ?? "";
                    total = info.TotalSize;
                    free = info.AvailableFreeSpace;
                }
            }
            catch { /* 读卷标失败不影响提示 */ }

            var drive = new UsbDriveInfo
            {
                Root = root,
                Letter = $"{letter}:",
                Label = label,
                TotalBytes = total,
                FreeBytes = free
            };
            DriveInserted?.Invoke(drive);
        }
        catch
        {
            // 探测失败忽略
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_source is not null)
            {
                _source.RemoveHook(WndProc);
                _source.Dispose();
            }
        }
        catch { /* 忽略 */ }
        _source = null;
    }
}
