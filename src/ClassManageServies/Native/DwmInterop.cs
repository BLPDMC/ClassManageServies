using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ClassManageServies.Native;

/// <summary>DWM 窗口外观设置（Win11 圆角；不支持时静默忽略）。</summary>
public static class DwmInterop
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int CornerRound = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyWindowChrome(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var corner = CornerRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

            var light = 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref light, sizeof(int));
        }
        catch
        {
            // 旧系统不支持该属性，忽略
        }
    }
}
