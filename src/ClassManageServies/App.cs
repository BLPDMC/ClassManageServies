using System.Windows;
using System.Windows.Threading;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;

namespace ClassManageServies;

/// <summary>WPF 应用入口：加载主题资源，启动后台服务（不自动显示窗口）。</summary>
public sealed class App : Application
{
    private readonly AppConfig _config;
    private readonly AppPaths _paths;
    private readonly SingleInstance _single;
    private AppHost? _host;

    public App(AppConfig config, AppPaths paths, SingleInstance single)
    {
        _config = config;
        _paths = paths;
        _single = single;

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Program.LogCrash("后台任务异常", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Tokens.xaml") });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Icons.xaml") });
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Styles.xaml") });

        _host = new AppHost(_config, _paths, _single);
        _host.Start();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Program.LogCrash("界面线程异常", e.Exception);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _host?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
