using ClassManageServies.Guard;
using ClassManageServies.Infrastructure;

namespace ClassManageServies;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // 未处理异常统一写日志，避免静默崩溃
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogCrash("后台线程异常", e.ExceptionObject as Exception);

        // 守护进程模式：只做心跳监控，不初始化界面
        var watchdogArg = args.FirstOrDefault(a => a.StartsWith("--watchdog="));
        if (watchdogArg is not null)
        {
            if (!int.TryParse(watchdogArg["--watchdog=".Length..], out var pid)) return;
            var hb = 5;
            var hbArg = args.FirstOrDefault(a => a.StartsWith("--heartbeat="));
            if (hbArg is not null) int.TryParse(hbArg["--heartbeat=".Length..], out hb);
            var evtName = args.FirstOrDefault(a => a.StartsWith("--shutdown-event="))?["--shutdown-event=".Length..];
            Watchdog.Run(pid, hb, evtName);
            return;
        }

        // ---- 单实例判断 ----
        using var single = new SingleInstance();
        if (!single.TryAcquire())
        {
            // 已有实例在运行：通知其打开主窗口，然后本进程静默退出
            for (var i = 0; i < 5; i++)
            {
                if (SingleInstance.NotifyExistingToOpen()) break;
                Thread.Sleep(300);
            }
            return;
        }

        var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        var config = ConfigLoader.Load(configPath);

        AppPaths paths;
        try
        {
            paths = new AppPaths(config);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show("数据目录初始化失败：" + ex.Message, "ClassManageServies",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            return;
        }

        single.StartIpcServer();

        var app = new App(config, paths, single);
        app.Run();
    }

    internal static void LogCrash(string title, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "error.log");
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {title}: {ex}\r\n";
            if (File.Exists(file) && new FileInfo(file).Length > 2 * 1024 * 1024)
                File.WriteAllText(file, "");
            File.AppendAllText(file, text);
        }
        catch { /* 写日志失败不影响主流程 */ }
    }
}
