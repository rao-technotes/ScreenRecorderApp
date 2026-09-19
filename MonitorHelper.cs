using System.Runtime.InteropServices;

namespace ScreenRecorderApp;

/// <summary>A physical screen: GDI device name (matches ScreenRecorderLib's DeviceName) plus its bounds in pixels.</summary>
public sealed record MonitorInfo(string Label, string DeviceName, int Left, int Top, int Width, int Height);

public static class MonitorHelper
{
    private const uint MonitorInfoPrimary = 1;
    private const uint WdaExcludeFromCapture = 0x11;

    public static List<MonitorInfo> GetMonitors()
    {
        var found = new List<(string Device, bool Primary, RECT Rect)>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref RECT rect, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(monitor, ref info))
                found.Add((info.szDevice, (info.dwFlags & MonitorInfoPrimary) != 0, info.rcMonitor));
            return true;
        }, IntPtr.Zero);

        return found
            .OrderBy(m => m.Device, StringComparer.OrdinalIgnoreCase)
            .Select((m, i) =>
            {
                int width = m.Rect.Right - m.Rect.Left;
                int height = m.Rect.Bottom - m.Rect.Top;
                string label = $"Screen {i + 1}{(m.Primary ? " (main)" : "")} — {width}×{height}";
                return new MonitorInfo(label, m.Device, m.Rect.Left, m.Rect.Top, width, height);
            })
            .ToList();
    }

    /// <summary>Hides the window from screen capture so neither the preview nor the recording contains the recorder itself.</summary>
    public static void ExcludeFromCapture(IntPtr hwnd) => SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }
}
