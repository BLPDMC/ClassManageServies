using System.Drawing;

namespace ClassManageServies.Tray;

/// <summary>加载应用图标，缺文件时回退到系统图标，保证程序不因资源缺失崩溃。</summary>
public static class AppIcons
{
    private static Icon? _tray;

    public static Icon Tray
    {
        get
        {
            if (_tray is not null) return _tray;
            var path = Path.Combine(AppContext.BaseDirectory, "Resources", "app.ico");
            _tray = File.Exists(path) ? new Icon(path) : SystemIcons.Application;
            return _tray;
        }
    }
}
