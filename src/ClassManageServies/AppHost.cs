using System.Diagnostics;
using ClassManageServies.Guard;
using ClassManageServies.Infrastructure;
using ClassManageServies.Models;
using ClassManageServies.Services;
using ClassManageServies.Tray;
using ClassManageServies.Views;

namespace ClassManageServies;

/// <summary>
/// 应用协调器：持有并串联后台服务、托盘与主窗口。
/// 首次启动静默驻托盘；再次运行通过单实例 IPC 唤出已运行实例的主窗口。
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly AppConfig _config;
    private readonly AppPaths _paths;
    private readonly SingleInstance _singleInstance;
    private readonly TrayController _tray;
    private readonly CameraService _camera;
    private readonly CaptureService _capture;
    private readonly ProcessTimelineService _timeline;
    private readonly StudyRecordingService _study;
    private readonly PersonAnalysisService _person;
    private readonly RollCallService _rollCall;
    private readonly DesktopShortcutService _shortcuts;
    private readonly UsbWatchService _usbWatch;
    private readonly ZipExportService _export;
    private readonly string _exitPassword;
    private readonly EventWaitHandle _shutdownEvent;
    private readonly string _shutdownEventName;

    private MainWindow? _mainWindow;
    private RecordingPreviewWindow? _previewWindow;
    private UsbToastWindow? _usbToast;
    private bool _exiting;
    private bool _started;

    public AppConfig Config => _config;
    public AppPaths Paths => _paths;
    public CaptureService Capture => _capture;
    public CameraService Camera => _camera;
    public ProcessTimelineService Timeline => _timeline;
    public StudyRecordingService Study => _study;
    public PersonAnalysisService Person => _person;
    public RollCallService RollCall => _rollCall;
    public DesktopShortcutService Shortcuts => _shortcuts;
    public ZipExportService Export => _export;
    public bool IsExiting => _exiting;
    /// <summary>最大化预览窗口是否已打开（此时主界面预览暂停抓取，避免重复占资源）。</summary>
    public bool IsRecordingPreviewOpen => _previewWindow is { IsLoaded: true };

    public AppHost(AppConfig config, AppPaths paths, SingleInstance singleInstance)
    {
        _config = config;
        _paths = paths;
        _singleInstance = singleInstance;
        _exitPassword = ReadOrCreateExitPassword();
        _shutdownEvent = Watchdog.CreateShutdownEvent(out _shutdownEventName);

        _tray = new TrayController(PostToUi);
        _tray.OpenMainWindowRequested += ShowMainWindow;
        _tray.ExitRequested += RequestExit;
        _tray.ToggleStudyRequested += ToggleStudyFromTray;

        _camera = new CameraService(paths, config.Capture);
        _capture = new CaptureService(config, paths, _camera);
        _timeline = new ProcessTimelineService(config, paths);
        _study = new StudyRecordingService(config, paths);
        // 录制中摄像头被录制占用，拍照/人物分析直接复用录制的最新帧
        _camera.FrameProvider = () => _study.TryGrabFrameBitmap();
        _person = new PersonAnalysisService(config, paths, _study);
        _rollCall = new RollCallService(config, paths, _camera);
        _shortcuts = new DesktopShortcutService(paths);
        _usbWatch = new UsbWatchService();
        _export = new ZipExportService(config, paths, _capture, _timeline);

        _usbWatch.DriveInserted += drive => PostToUi(() => ShowUsbToast(drive));

        _study.RecordingStateChanged += ok =>
        {
            _tray.SetStudyState(ok);
            if (!ok) PostToUi(() => { try { _previewWindow?.Close(); } catch { } });
        };
        _singleInstance.OpenRequested += ShowMainWindow;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;

        _capture.Start();
        _timeline.Start();
        _person.Start();
        _shortcuts.Start();
        _usbWatch.Start();

        if (_config.Guard.WatchdogEnabled)
            Watchdog.Spawn(Environment.ProcessId, _config.Guard.WatchdogHeartbeatSeconds, _shutdownEventName);

        RunStartupProgram();

        // 首次运行：不显示主窗口，仅驻留托盘
        _tray.ShowBalloon("ClassManageServies", "已在后台运行，双击托盘图标打开主窗口");
    }

    /// <summary>程序启动后自动运行设置中指定的程序（延迟约 2 秒，失败不影响主流程）。</summary>
    private void RunStartupProgram()
    {
        if (!_config.General.AutoStartProgram) return;
        var path = (_config.General.StartProgramPath ?? "").Trim().Trim('"');
        if (path.Length == 0 || !File.Exists(path)) return;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000);
                Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(path) ?? ""
                });
            }
            catch { /* 启动失败不影响主流程 */ }
        });
    }

    /// <summary>打开最大化录制预览窗口（录制中才可打开，重复调用会激活已有窗口）。</summary>
    public void OpenRecordingPreview()
    {
        if (_exiting) return;
        PostToUi(() =>
        {
            if (_exiting || !_study.IsRecording) return;
            if (_previewWindow is { IsLoaded: true })
            {
                _previewWindow.Activate();
                return;
            }
            var win = new RecordingPreviewWindow(this);
            _previewWindow = win;
            win.Closed += (_, _) => { if (ReferenceEquals(_previewWindow, win)) _previewWindow = null; };
            win.Show();
        });
    }

    /// <summary>用系统默认程序打开文件。</summary>
    public void OpenFile(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
                Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
            else
                ShowToast("文件不存在");
        }
        catch (Exception ex) { ShowToast("打开文件失败：" + ex.Message); }
    }

    private void PostToUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }
        try { dispatcher.BeginInvoke(action); } catch { /* 关闭过程中忽略 */ }
    }

    /// <summary>可由任意线程调用（托盘、单实例 IPC）。</summary>
    public void ShowMainWindow()
    {
        if (_exiting) return;
        PostToUi(() =>
        {
            if (_exiting) return;
            if (_mainWindow is null)
            {
                _mainWindow = new MainWindow(this);
            }
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            if (_mainWindow.WindowState == System.Windows.WindowState.Minimized)
                _mainWindow.WindowState = System.Windows.WindowState.Normal;
            _mainWindow.Activate();
            // 置顶一次再取消，确保从后台被带到最前
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
            _mainWindow.Focus();
        });
    }

    public void HideMainWindow()
    {
        PostToUi(() =>
        {
            if (_mainWindow is { IsVisible: true }) _mainWindow.Hide();
        });
    }

    public void ShowToast(string message)
    {
        PostToUi(() => _mainWindow?.ShowToastMessage(message));
    }

    /// <summary>在右下角弹出强置顶的 U 盘插入提示（同一时间只保留一个，重复插入时更新内容并重置倒计时）。</summary>
    private void ShowUsbToast(UsbDriveInfo drive)
    {
        if (_exiting) return;
        try
        {
            if (_usbToast is null || !_usbToast.IsLoaded)
            {
                var win = new UsbToastWindow(this);
                _usbToast = win;
                win.Closed += (_, _) => { if (ReferenceEquals(_usbToast, win)) _usbToast = null; };
                win.Show();
            }
            _usbToast.ShowDrive(drive);
        }
        catch { /* 提示失败不影响主流程 */ }
    }

    public void OpenDataFolder()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.Root}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast("打开数据目录失败：" + ex.Message); }
    }

    public void OpenFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            else
                ShowToast("目录不存在");
        }
        catch (Exception ex) { ShowToast("打开目录失败：" + ex.Message); }
    }

    public void RevealFile(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path.GetDirectoryName(fullPath)}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { ShowToast("打开文件位置失败：" + ex.Message); }
    }

    private void ToggleStudyFromTray()
    {
        if (_study.IsRecording)
            _tray.ShowBalloon("自习监控", "停止需在主界面中输入口令");
        else
            ShowMainWindow();
    }

    private void RequestExit()
    {
        PostToUi(() =>
        {
            if (_exiting) return;
            if (_config.Guard.PreventExitWithoutPassword)
            {
                var dlg = new ExitDialog(_exitPassword);
                if (_mainWindow is { IsVisible: true }) dlg.Owner = _mainWindow;
                else dlg.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen;
                if (dlg.ShowDialog() != true) return;
            }
            ExitApplication();
        });
    }

    public void ExitApplication()
    {
        if (_exiting) return;
        _exiting = true;

        // 先通知守护进程"本次是正常退出"，避免退出后被重新拉起
        try { _shutdownEvent.Set(); } catch { }

        try { _previewWindow?.Close(); } catch { }
        try { _usbToast?.Close(); } catch { }
        try { _usbWatch.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
        try { _timeline.Dispose(); } catch { }
        try { _person.Dispose(); } catch { }
        try { _rollCall.Dispose(); } catch { }
        try { _shortcuts.Dispose(); } catch { }
        try { _study.Dispose(); } catch { }
        try { _camera.Dispose(); } catch { }
        try { _tray.Dispose(); } catch { }
        try { _mainWindow?.Close(); } catch { }
        try { _singleInstance.Dispose(); } catch { }
        try { _shutdownEvent.Dispose(); } catch { }

        try { System.Windows.Application.Current?.Shutdown(); } catch { }
    }

    private string ReadOrCreateExitPassword()
    {
        var file = Path.Combine(_paths.Root, ".exitkey");
        try
        {
            if (File.Exists(file)) return File.ReadAllText(file).Trim();
            var pwd = Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(file, pwd);
            try { File.SetAttributes(file, FileAttributes.Hidden); } catch { }
            return pwd;
        }
        catch
        {
            return "classmanage";
        }
    }

    public void Dispose()
    {
        if (_exiting) return;
        _exiting = true;
        try { _shutdownEvent.Set(); } catch { }
        try { _usbWatch.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
        try { _timeline.Dispose(); } catch { }
        try { _person.Dispose(); } catch { }
        try { _rollCall.Dispose(); } catch { }
        try { _shortcuts.Dispose(); } catch { }
        try { _study.Dispose(); } catch { }
        try { _camera.Dispose(); } catch { }
        try { _tray.Dispose(); } catch { }
        try { _singleInstance.Dispose(); } catch { }
        try { _shutdownEvent.Dispose(); } catch { }
    }

    /// <summary>把当前内存配置写回 config.json（界面开关持久化用）。</summary>
    public void SaveConfig()
    {
        try { ConfigLoader.Save(_config, _paths.ConfigFile); }
        catch { /* 写回失败不影响运行 */ }
    }
}
