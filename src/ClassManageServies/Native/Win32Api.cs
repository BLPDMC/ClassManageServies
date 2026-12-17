using System.Runtime.InteropServices;
using System.Text;

namespace ClassManageServies.Native;

/// <summary>前台窗口 / 进程 / 窗口拖动相关的 Win32 API 封装。</summary>
public static class Win32Api
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private const int SW_RESTORE = 9;
    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    /// <summary>
    /// 强制把窗口提到最顶层（HWND_TOPMOST 且不激活）。
    /// 普通 Window.Topmost 只是设置一次置顶标志，会被后出现的其他置顶窗口（如希沃管家的弹窗）
    /// 压到下面；周期性调用本方法会重新把窗口移到置顶层的最上面。
    /// </summary>
    public static void ForceTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            // 同时把扩展样式设为 TOPMOST + TOOLWINDOW + NOACTIVATE，
            // 再 SetWindowPos(HWND_TOPMOST) 把窗口移到置顶层最上面（不抢焦点）。
            // 80ms 级重声明可以压过希沃管家这类会反复置顶的弹窗。
            var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            var want = ex | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            want &= ~WS_EX_APPWINDOW;
            if (want != ex) SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(want));

            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        catch { /* 忽略 */ }
    }

    /// <summary>把窗口设为工具窗口：不出现在任务栏和 Alt+Tab 列表中。</summary>
    public static void MakeToolWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        }
        catch { /* 忽略 */ }
    }

    public sealed record ForegroundInfo(IntPtr Handle, string Title, uint ProcessId, string ProcessName);

    /// <summary>获取当前前台窗口的句柄、标题与所属进程。</summary>
    public static ForegroundInfo GetForegroundInfo()
    {
        try
        {
            var handle = GetForegroundWindow();
            if (handle == IntPtr.Zero) return new ForegroundInfo(IntPtr.Zero, "", 0, "");

            var sb = new StringBuilder(512);
            GetWindowText(handle, sb, sb.Capacity);
            GetWindowThreadProcessId(handle, out var pid);

            string processName = "";
            try
            {
                if (pid != 0)
                {
                    using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                    processName = p.ProcessName;
                }
            }
            catch { /* 进程可能已退出 */ }

            return new ForegroundInfo(handle, sb.ToString(), pid, processName);
        }
        catch
        {
            return new ForegroundInfo(IntPtr.Zero, "", 0, "");
        }
    }

    /// <summary>无边框窗口拖动：在标题栏 mousedown 时调用，把窗口交给系统移动。</summary>
    public static void BeginWindowDrag(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            ReleaseCapture();
            SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
        catch { /* 忽略 */ }
    }

    /// <summary>把一个进程的主窗口拉到前台（用于 IPC 打开已有实例）。</summary>
    public static void BringToFront(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (p.MainWindowHandle != IntPtr.Zero)
            {
                ShowWindow(p.MainWindowHandle, SW_RESTORE);
                SetForegroundWindow(p.MainWindowHandle);
            }
        }
        catch { /* 忽略 */ }
    }

    /// <summary>判断进程是否仍存活（用于守护进程心跳）。</summary>
    public static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }
}
