using System.Windows.Controls;

namespace ClassManageServies.Views.Pages;

/// <summary>页面约定：由主窗口在切换页面/每秒节拍时统一驱动刷新。</summary>
public interface IPage
{
    /// <summary>页面被切换到前台时调用（可做一次完整刷新）。</summary>
    void OnActivated();

    /// <summary>主窗口每秒调用一次（仅当前可见页面）。</summary>
    void OnTick();
}

public static class PageUtil
{
    public static string LetterOf(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var c = name.Trim()[0];
        return char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c).ToString() : "#";
    }

    public static string FormatDuration(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
}
