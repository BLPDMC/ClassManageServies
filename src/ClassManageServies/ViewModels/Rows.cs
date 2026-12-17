using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using ClassManageServies.Models;

namespace ClassManageServies.ViewModels;

internal static class UiBrush
{
    public static readonly Brush Ink = Freeze("#1D2129");
    public static readonly Brush Ink2 = Freeze("#4E5969");
    public static readonly Brush Ink3 = Freeze("#8A919E");
    public static readonly Brush Green = Freeze("#0F8058");
    public static readonly Brush Red = Freeze("#D92D20");
    public static readonly Brush Amber = Freeze("#B25B00");
    public static readonly Brush Accent = Freeze("#165DFF");

    private static Brush Freeze(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }
}

/// <summary>进程时间线一行。</summary>
public sealed class TimelineRow
{
    public string TimeText { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public string PidText { get; init; } = "";
    public string Letter { get; init; } = "?";
    public string EventText { get; init; } = "";
    public Brush EventBrush { get; init; } = UiBrush.Ink3;
    public Visibility ProtectedVisibility { get; init; } = Visibility.Collapsed;
    public string ToolTipText { get; init; } = "";
}

/// <summary>自习课录制会话一行。</summary>
public sealed class SessionRow
{
    public string SessionId { get; init; } = "";
    public string StartText { get; init; } = "";
    public string DurationText { get; init; } = "";
    public string StateText { get; init; } = "";
    public Brush StateBrush { get; init; } = UiBrush.Ink3;
    public string SegmentsText { get; init; } = "0";
    public string ExceedText { get; init; } = "—";
    public Brush ExceedBrush { get; init; } = UiBrush.Ink3;
    public string FileText { get; init; } = "—";
    public string ToolTipText { get; init; } = "";
    public bool CanOpen { get; init; }
}

/// <summary>抓拍记录一行。</summary>
public sealed class CaptureRow
{
    public string Id { get; init; } = "";
    public string TimeText { get; init; } = "";
    public string TriggerText { get; init; } = "";
    public string TitleText { get; init; } = "—";
    public string ScreenText { get; init; } = "—";
    public string CameraText { get; init; } = "—";
    public string ToolTipText { get; init; } = "";
    public string ScreenFullPath { get; init; } = "";
    public string CameraFullPath { get; init; } = "";
}

/// <summary>人物归档文件一行（图片/视频）。</summary>
public sealed class PersonFileRow
{
    public string FullPath { get; init; } = "";
    public string NameText { get; init; } = "";
    public string KindText { get; init; } = "JPG";
    public string MetaText { get; init; } = "";
    public ImageSource? Thumbnail { get; init; }
}

/// <summary>桌面快捷方式事件一行。</summary>
public sealed class ShortcutEventRow
{
    public string TimeText { get; init; } = "";
    public string KindText { get; init; } = "";
    public Brush KindBrush { get; init; } = UiBrush.Ink3;
    public string NameText { get; init; } = "";
    public string TargetText { get; init; } = "—";
}

/// <summary>受保护进程规则一行（开关可双向绑定）。</summary>
public sealed class RuleRow : INotifyPropertyChanged
{
    private bool _protect;

    public string ProcessName { get; init; } = "";

    public bool Protect
    {
        get => _protect;
        set
        {
            if (_protect == value) return;
            _protect = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
