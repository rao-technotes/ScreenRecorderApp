using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ScreenRecorderApp;

/// <summary>
/// Recolors the native (non-client) title bar via DWM so it follows the app's
/// Material theme. Requires Windows 11 (build 22000+); calls are no-ops (ignored
/// HRESULT) on older Windows so the app still runs fine there with the default frame.
/// </summary>
internal static class TitleBarHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    public static void Apply(Window window, Color captionColor, bool isDarkTheme)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        SetAttribute(hwnd, DwmwaUseImmersiveDarkMode, isDarkTheme ? 1 : 0);
        SetAttribute(hwnd, DwmwaCaptionColor, ToColorRef(captionColor));
        SetAttribute(hwnd, DwmwaTextColor, ToColorRef(ContrastingTextColor(captionColor)));
        SetAttribute(hwnd, DwmwaBorderColor, ToColorRef(captionColor));
    }

    private static void SetAttribute(IntPtr hwnd, int attribute, int value) =>
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private static Color ContrastingTextColor(Color background)
    {
        double luminance = (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255;
        return luminance > 0.55 ? Colors.Black : Colors.White;
    }
}
