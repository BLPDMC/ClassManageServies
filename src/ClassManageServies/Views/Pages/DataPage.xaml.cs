using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassManageServies.Models;
using ClassManageServies.ViewModels;

namespace ClassManageServies.Views.Pages;

/// <summary>数据查看页：人物归档图片/视频 + 桌面快捷方式变化记录。</summary>
public partial class DataPage : UserControl, IPage
{
    private const int MaxPersonItems = 120;
    private readonly AppHost _host;
    private readonly ObservableCollection<PersonFileRow> _personRows = new();
    private readonly ObservableCollection<ShortcutEventRow> _shortcutRows = new();

    public DataPage(AppHost host)
    {
        _host = host;
        InitializeComponent();
        PersonList.ItemsSource = _personRows;
        ShortcutList.ItemsSource = _shortcutRows;
    }

    public void OnActivated() => RefreshAll();

    public void OnTick()
    {
        // 快捷方式状态文字随时间更新（每 3 秒左右即可，这里跟随全局 1 秒 tick 刷新文字，开销可忽略）
        ShortcutStatus.Text = _host.Shortcuts.Status;
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshAll();

    private async void RefreshAll()
    {
        RefreshShortcuts();
        await RefreshPersonFilesAsync();
    }

    // ---------- 人物归档 ----------

    private async Task RefreshPersonFilesAsync()
    {
        var paths = _host.Paths;
        var files = await Task.Run(() =>
        {
            var list = new List<(string Path, string Kind)>();
            try
            {
                if (Directory.Exists(paths.PersonCamera))
                {
                    foreach (var f in Directory.EnumerateFiles(paths.PersonCamera, "*.jpg"))
                        list.Add((f, "JPG"));
                }
                if (Directory.Exists(paths.PersonRecording))
                {
                    foreach (var sessionDir in Directory.EnumerateDirectories(paths.PersonRecording))
                    {
                        var images = Path.Combine(sessionDir, "images");
                        if (Directory.Exists(images))
                        {
                            foreach (var f in Directory.EnumerateFiles(images, "*.jpg"))
                                list.Add((f, "JPG"));
                        }
                        var clips = Path.Combine(sessionDir, "clips");
                        if (Directory.Exists(clips))
                        {
                            foreach (var f in Directory.EnumerateFiles(clips, "*.mp4"))
                                list.Add((f, "MP4"));
                        }
                    }
                }
            }
            catch { /* 枚举失败返回已有结果 */ }
            return list
                .Select(x => new FileInfo(x.Path))
                .Where(fi => fi.Exists)
                .OrderByDescending(fi => fi.LastWriteTime)
                .Take(MaxPersonItems)
                .Select(fi => (fi.FullName, Kind: fi.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ? "MP4" : "JPG", fi.LastWriteTime, fi.Length))
                .ToList();
        });

        var imageCount = files.Count(f => f.Kind == "JPG");
        var videoCount = files.Count(f => f.Kind == "MP4");

        _personRows.Clear();
        foreach (var f in files)
        {
            ImageSource? thumb = null;
            if (f.Kind == "JPG")
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 128;
                    bmp.UriSource = new Uri(f.FullName, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    thumb = bmp;
                }
                catch { /* 坏图不显示缩略图 */ }
            }

            var displayName = Path.GetFileName(f.FullName);
            if (f.Kind == "MP4")
            {
                var session = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f.FullName)));
                if (!string.IsNullOrEmpty(session)) displayName = $"{session} / {displayName}";
            }

            _personRows.Add(new PersonFileRow
            {
                FullPath = f.FullName,
                NameText = displayName,
                KindText = f.Kind,
                MetaText = $"{f.LastWriteTime:yyyy-MM-dd HH:mm:ss} · {FormatSize(f.Length)}",
                Thumbnail = thumb
            });
        }

        PersonSummary.Text = $"图片 {imageCount} · 视频 {videoCount}";
        PersonEmpty.Visibility = _personRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.#") + " MB";
        return (bytes / 1024.0 / 1024 / 1024).ToString("0.##") + " GB";
    }

    private void OnOpenPersonFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PersonFileRow row })
            _host.OpenFile(row.FullPath);
    }

    private void OnRevealPersonFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PersonFileRow row })
            _host.RevealFile(row.FullPath);
    }

    private void OnOpenPersonFolderClick(object sender, RoutedEventArgs e) => _host.OpenFolder(_host.Paths.PersonArchive);

    // ---------- 桌面快捷方式记录 ----------

    private void RefreshShortcuts()
    {
        var events = _host.Shortcuts.ReadRecent(200);
        _shortcutRows.Clear();
        foreach (var ev in events)
        {
            var created = !string.Equals(ev.Kind, "removed", StringComparison.OrdinalIgnoreCase);
            _shortcutRows.Add(new ShortcutEventRow
            {
                TimeText = ev.Time.ToString("MM-dd HH:mm:ss"),
                KindText = created ? "新增" : "移除",
                KindBrush = created ? UiBrush.Green : UiBrush.Amber,
                NameText = ev.Name,
                TargetText = string.IsNullOrWhiteSpace(ev.Target) ? "—" : ev.Target
            });
        }
        ShortcutStatus.Text = _host.Shortcuts.Status;
        ShortcutEmpty.Visibility = _shortcutRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
