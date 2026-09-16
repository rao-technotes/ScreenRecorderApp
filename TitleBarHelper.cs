using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ScreenRecorderApp;

/// <summary>
/// Tints the thin DWM window border/accent to match the app's Material theme.
/// Requires Windows 11 (build 22000+); the call is ignored on older Windows,
/// which just keeps the default frame.
/// </summary>
internal static class TitleBarHelper
{
    private const int DwmwaBorderColor = 34;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    public static void Apply(Window window, Color accentColor)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        int colorRef = accentColor.R | (accentColor.G << 8) | (accentColor.B << 16);
        DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref colorRef, sizeof(int));
    }
}
