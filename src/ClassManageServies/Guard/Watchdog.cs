using System.Diagnostics;
using ClassManageServies.Native;

namespace ClassManageServies.Guard;

/// <summary>
/// 守护进程：以独立进程运行（--watchdog={主进程PID}），定期检测主进程是否存活，
/// 一旦被意外结束就重新拉起。
/// 主进程通过具名事件通知"正常退出"，守护进程收到后立即结束，避免退出后又被拉起。
/// </summary>
public static class Watchdog
{
    private const string GlobalEvent = @"Global\ClassManageServies_Shutdown_v1";
    private const string LocalEvent = @"Local\ClassManageServies_Shutdown_v1";
    private const int MainPid = 0;

    /// <summary>主进程创建"正常退出"信号事件（并在启动时复位）。</summary>
    public static EventWaitHandle CreateShutdownEvent(out string eventName)
    {
        try
        {
            var e = new EventWaitHandle(false, EventResetMode.ManualReset, GlobalEvent);
            e.Reset();
            eventName = GlobalEvent;
            return e;
        }
        catch
        {
            var e = new EventWaitHandle(false, EventResetMode.ManualReset, LocalEvent);
            e.Reset();
            eventName = LocalEvent;
            return e;
        }
    }

    public static void Run(int mainPid, int heartbeatSeconds, string? shutdownEventName)
    {
        var interval = Math.Clamp(heartbeatSeconds, 1, 60) * 1000;
        var exe = Environment.ProcessPath;

        EventWaitHandle? evt = null;
        if (!string.IsNullOrEmpty(shutdownEventName))
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(shutdownEventName, out var opened))
                    evt = opened;
            }
            catch { evt = null; }
        }

        try
        {
            while (true)
            {
                if (evt is not null)
                {
                    if (evt.WaitOne(interval)) return; // 主进程正常退出
                }
                else
                {
                    Thread.Sleep(interval);
                }

                if (Win32Api.IsProcessAlive(mainPid)) continue;

                // 主进程消失且未收到退出信号：视为被强制结束，重新拉起
                try
                {
                    if (exe is not null && File.Exists(exe))
                    {
                        Process.Start(new ProcessStartInfo(exe)
                        {
                            UseShellExecute = true
                        });
                    }
                }
                catch { /* 忽略 */ }
                return;
            }
        }
        finally
        {
            evt?.Dispose();
        }
    }

    /// <summary>主进程启动一个守护子进程。</summary>
    public static void Spawn(int mainPid, int heartbeatSeconds, string? shutdownEventName)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null || !File.Exists(exe)) return;
            var args = $"--watchdog={mainPid} --heartbeat={Math.Clamp(heartbeatSeconds, 1, 60)}";
            if (!string.IsNullOrEmpty(shutdownEventName))
                args += $" --shutdown-event={shutdownEventName}";
            Process.Start(new ProcessStartInfo(exe)
            {
                Arguments = args,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { /* 忽略 */ }
    }
}
