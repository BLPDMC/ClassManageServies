using System.Windows;
using System.Windows.Controls;
using ClassManageServies.Services;
using Microsoft.Win32;

namespace ClassManageServies.Views.Pages;

/// <summary>设置页：录制帧率/分辨率、预览帧率、摄像头选择、启动后运行的程序。</summary>
public partial class SettingsPage : UserControl, IPage
{
    private readonly AppHost _host;
    private bool _loading;
    private bool _camerasLoaded;

    public SettingsPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        LoadFromConfig();
        DataRootText.Text = host.Paths.Root;
    }

    public void OnActivated()
    {
        LoadFromConfig();
        if (!_camerasLoaded) _ = LoadCamerasAsync();
    }

    public void OnTick() { }

    private void LoadFromConfig()
    {
        _loading = true;
        try
        {
            var study = _host.Config.Study;
            var fps = Math.Clamp(study.OutputFps, 5, 30);
            Fps15.IsChecked = fps < 20;
            Fps24.IsChecked = fps >= 20 && fps < 28;
            Fps30.IsChecked = fps >= 28;

            var w = study.OutputWidth;
            var h = study.OutputHeight;
            Res0.IsChecked = w <= 0 || h <= 0;
            Res1080.IsChecked = w == 1920 && h == 1080;
            Res900.IsChecked = w == 1600 && h == 900;
            Res720.IsChecked = w == 1280 && h == 720;
            if (Res0.IsChecked != true && Res1080.IsChecked != true && Res900.IsChecked != true && Res720.IsChecked != true)
                Res0.IsChecked = true;

            var pfps = Math.Clamp(study.PreviewFps, 1, 30);
            P10.IsChecked = pfps < 13;
            P15.IsChecked = pfps >= 13 && pfps < 18;
            P20.IsChecked = pfps >= 18 && pfps < 25;
            P30.IsChecked = pfps >= 25;

            CameraEnabledToggle.IsChecked = _host.Config.Capture.CameraEnabled;
            AutoStartToggle.IsChecked = _host.Config.General.AutoStartProgram;
            StartPathBox.Text = _host.Config.General.StartProgramPath ?? "";
        }
        finally
        {
            _loading = false;
        }
    }

    private void Save(string message = "已保存")
    {
        _host.SaveConfig();
        _host.ShowToast(message);
    }

    // ---------- 录制参数 ----------

    private void OnFpsChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var v)) return;
        _host.Config.Study.OutputFps = Math.Clamp(v, 5, 30);
        Save("录制帧率已设为 " + v + " 帧");
    }

    private void OnResChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag }) return;
        var parts = tag.Split('x');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h)) return;
        _host.Config.Study.OutputWidth = w;
        _host.Config.Study.OutputHeight = h;
        Save(w <= 0 ? "录制分辨率：跟随屏幕" : $"录制分辨率已设为 {w}×{h}");
    }

    private void OnPreviewFpsChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var v)) return;
        _host.Config.Study.PreviewFps = Math.Clamp(v, 1, 30);
        Save("预览帧率已设为 " + v + " 帧");
    }

    // ---------- 摄像头 ----------

    private void OnCameraEnabledClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Config.Capture.CameraEnabled = CameraEnabledToggle.IsChecked == true;
        Save(_host.Config.Capture.CameraEnabled ? "抓拍拍照已开启" : "抓拍拍照已关闭");
    }

    private async void OnProbeCamerasClick(object sender, RoutedEventArgs e)
    {
        await LoadCamerasAsync(force: true);
    }

    private async Task LoadCamerasAsync(bool force = false)
    {
        if (_camerasLoaded && !force) return;
        _camerasLoaded = true;
        CameraHint.Text = "正在检测摄像头…";
        List<int> found;
        try
        {
            found = await Task.Run(() => CameraService.ProbeCameras(4));
        }
        catch
        {
            found = new List<int>();
        }
        // 通过 ffmpeg 读取 dshow 摄像头名称，显示更直观
        List<string> deviceNames = new();
        try
        {
            var ffmpeg = FfmpegTools.ResolvePath(_host.Config.Study.FfmpegPath);
            if (ffmpeg is not null)
                deviceNames = await Task.Run(() => FfmpegTools.ListVideoDevices(ffmpeg));
        }
        catch { /* 名称获取失败不影响选择 */ }

        CameraList.Children.Clear();
        var current = Math.Clamp(_host.Config.Capture.CameraIndex, 0, 9);
        var indices = new SortedSet<int>(found);
        indices.Add(current);
        var style = (Style)FindResource("SegmentedItemStyle");
        _loading = true;
        try
        {
            foreach (var idx in indices)
            {
                var available = found.Contains(idx);
                var name = idx < deviceNames.Count ? " · " + deviceNames[idx] : "";
                var rb = new RadioButton
                {
                    Style = style,
                    GroupName = "CameraPick",
                    Content = $"摄像头 {idx + 1}{name}" + (available ? "" : "（未检测到）"),
                    Tag = idx.ToString(),
                    IsChecked = idx == current,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                rb.Checked += OnCameraPicked;
                CameraList.Children.Add(rb);
            }
        }
        finally
        {
            _loading = false;
        }
        CameraHint.Text = found.Count > 0
            ? $"检测到 {found.Count} 个摄像头"
            : "未检测到可用摄像头";
    }

    private void OnCameraPicked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var idx)) return;
        if (_host.Config.Capture.CameraIndex == idx) return;
        _host.Config.Capture.CameraIndex = idx;
        _host.Camera.ResetProbe();
        Save($"已切换为摄像头 {idx + 1}");
    }

    // ---------- 启动后运行的程序 ----------

    private void OnAutoStartClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _host.Config.General.AutoStartProgram = AutoStartToggle.IsChecked == true;
        Save(_host.Config.General.AutoStartProgram ? "已开启启动后自动运行" : "已关闭启动后自动运行");
    }

    private void OnBrowseStartProgram(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要自动运行的程序",
            Filter = "程序|*.exe;*.bat;*.cmd;*.lnk|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            StartPathBox.Text = dlg.FileName;
            ApplyStartProgram();
        }
    }

    private void OnApplyStartProgram(object sender, RoutedEventArgs e) => ApplyStartProgram();

    private void ApplyStartProgram()
    {
        var path = (StartPathBox.Text ?? "").Trim().Trim('"');
        _host.Config.General.StartProgramPath = path;
        _host.SaveConfig();
        if (path.Length > 0 && !File.Exists(path))
        {
            _host.ShowToast("已保存路径，但文件不存在");
            return;
        }
        _host.ShowToast(path.Length == 0 ? "已清空启动程序路径" : "启动程序路径已保存");
    }

    // ---------- 数据 ----------

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e) => _host.OpenDataFolder();

    private void OnChangeDataFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFolderDialog
            {
                Title = "选择数据目录（建议选择非还原分区，如 D 盘）",
                InitialDirectory = _host.Paths.Root
            };
            if (dlg.ShowDialog() != true) return;
            var folder = (dlg.FolderName ?? "").Trim();
            if (folder.Length == 0) return;
            _host.Config.General.DataRoot = folder;
            _host.SaveConfig();
            DataRootText.Text = folder + "（重启程序后生效）";
            _host.ShowToast("数据目录已保存，重启程序后生效");
        }
        catch (Exception ex)
        {
            _host.ShowToast("选择目录失败：" + ex.Message);
        }
    }
}
