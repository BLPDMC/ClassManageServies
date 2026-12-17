using ClassManageServies.Models;
using Forms = System.Windows.Forms;

namespace ClassManageServies.Tray;

/// <summary>系统托盘图标与菜单（WPF 下复用 WinForms NotifyIcon，最稳妥）。</summary>
public sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _notify;
    private readonly Forms.ToolStripMenuItem _studyToggle;
    private readonly Action<Action> _postToUi;

    public event Action? OpenMainWindowRequested;
    public event Action? ExitRequested;
    public event Action? ToggleStudyRequested;

    public TrayController(Action<Action> postToUi)
    {
        _postToUi = postToUi;

        var menu = new Forms.ContextMenuStrip();

        var open = new Forms.ToolStripMenuItem("打开主窗口");
        open.Click += (_, _) => OpenMainWindowRequested?.Invoke();
        menu.Items.Add(open);
        menu.Items.Add(new Forms.ToolStripSeparator());

        _studyToggle = new Forms.ToolStripMenuItem("开始自习课监控");
        _studyToggle.Click += (_, _) => ToggleStudyRequested?.Invoke();
        menu.Items.Add(_studyToggle);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var exit = new Forms.ToolStripMenuItem("退出程序…");
        exit.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(exit);

        _notify = new Forms.NotifyIcon
        {
            Icon = AppIcons.Tray,
            Text = "ClassManageServies · 后台运行中",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notify.DoubleClick += (_, _) => OpenMainWindowRequested?.Invoke();
    }

    private void OnUi(Action action)
    {
        try { _postToUi(action); } catch { /* 忽略 */ }
    }

    public void SetStudyState(bool recording)
    {
        OnUi(() =>
        {
            _studyToggle.Text = recording ? "停止自习课监控…" : "开始自习课监控";
            _notify.Text = recording
                ? "ClassManageServies · 正在录制自习课"
                : "ClassManageServies · 后台运行中";
        });
    }

    public void ShowBalloon(string title, string text)
    {
        OnUi(() =>
        {
            try { _notify.ShowBalloonTip(3000, title, text, Forms.ToolTipIcon.Info); } catch { }
        });
    }

    public void Dispose()
    {
        try
        {
            _notify.Visible = false;
            _notify.Dispose();
        }
        catch { /* 忽略 */ }
    }
}
