using System.Windows.Controls;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using ClassManageServies.Models;
using ClassManageServies.Native;
using ClassManageServies.ViewModels;

namespace ClassManageServies.Views.Pages;

public partial class OverviewPage : UserControl, IPage
{
    private readonly ObservableCollection<TimelineRow> _recent = new();

    protected AppHost Host { get; }
    private MainWindow? Shell => Window.GetWindow(this) as MainWindow;
    private void Toast(string message) => Host.ShowToast(message);

    public OverviewPage(AppHost host)
    {
        Host = host;
        InitializeComponent();
        RecentList.ItemsSource = _recent;
        var iv = Math.Max(1, host.Config.Capture.IntervalMinutes);
        StatCapturesSub.Text = $"每 {iv} 分钟 · 界面变化时";
    }

    public void OnActivated() => OnTick();

    public void OnTick()
    {
        if (!IsVisible) return;

        StatCaptures.Text = Host.Capture.TotalCaptures.ToString();
        StatEvents.Text = Host.Timeline.TotalEvents.ToString();
        StatRunning.Text = Host.Timeline.RunningProcesses.ToString();

        var recording = Host.Study.IsRecording;
        StatRecord.Text = recording ? "录制中" : "未在录制";
        StatRecord.Foreground = (Brush)FindResource(recording ? "Brush.Red" : "Brush.Ink");
        StatRecordSub.Text = recording ? "口令停止 · 分段拼接中" : "口令开启 · 口令关闭";

        KvCamera.Text = Host.Camera.Status;
        try
        {
            var fg = Win32Api.GetForegroundInfo();
            KvForeground.Text = string.IsNullOrWhiteSpace(fg.Title) ? "—" : fg.Title;
        }
        catch { KvForeground.Text = "—"; }

        var last = Host.Capture.LastCaptureAt;
        KvLastCapture.Text = last == DateTime.MinValue ? "—" : last.ToString("HH:mm:ss");

        // 最近 8 条进程事件（每秒刷新一次即可）
        var events = Host.Timeline.GetTimeline(8);
        if (_recent.Count == events.Count && _recent.Count > 0 && _recent[0].ToolTipText == Signature(events[0]))
            return;
        _recent.Clear();
        foreach (var ev in events) _recent.Add(ToRow(ev));
    }

    private static string Signature(ProcessTimelineEvent ev) => $"{ev.Id}|{ev.EventType}";

    internal static TimelineRow ToRow(ProcessTimelineEvent ev)
    {
        var (text, brush) = ev.EventType switch
        {
            ProcessEventType.Started => ("启动", UiBrush.Green),
            ProcessEventType.Stopped => ("退出", UiBrush.Ink3),
            ProcessEventType.Restarted => ("重新拉起", UiBrush.Amber),
            _ => ("事件", UiBrush.Ink3)
        };
        return new TimelineRow
        {
            TimeText = ev.Timestamp.ToString("HH:mm:ss"),
            ProcessName = ev.ProcessName,
            PidText = ev.Pid.ToString(),
            Letter = PageUtil.LetterOf(ev.ProcessName),
            EventText = text,
            EventBrush = brush,
            ProtectedVisibility = ev.Protected ? Visibility.Visible : Visibility.Collapsed,
            ToolTipText = Signature(ev)
        };
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _recent.Clear();
        OnTick();
        Toast("已刷新");
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e) => Host.OpenDataFolder();

    private void OnJumpProcessClick(object sender, RoutedEventArgs e) => Shell?.Navigate("process");
}
