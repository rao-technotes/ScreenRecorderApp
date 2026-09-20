using System.Runtime.InteropServices;

namespace ScreenRecorderApp;

/// <summary>A physical screen: GDI device name (matches ScreenRecorderLib's DeviceName) plus its bounds in pixels.</summary>
public sealed record MonitorInfo(string Label, string DeviceName, int Left, int Top, int Width, int Height);

public static class MonitorHelper
{
    private const uint MonitorInfoPrimary = 1;
    private const uint WdaNone = 0;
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

    /// <summary>
    /// Hides (or shows again) the window in every screen capture, including Snipping Tool, so the recording
    /// doesn't contain the recorder itself. Only meant to be on while recording.
    /// </summary>
    public static void SetExcludedFromCapture(IntPtr hwnd, bool excluded) =>
        SetWindowDisplayAffinity(hwnd, excluded ? WdaExcludeFromCapture : WdaNone);

    /// <summary>Screen rectangle of a window in physical pixels; false if it is minimized or gone.</summary>
    public static bool TryGetWindowBounds(IntPtr hwnd, out System.Windows.Int32Rect bounds)
    {
        bounds = default;
        if (hwnd == IntPtr.Zero || IsIconic(hwnd) || !GetWindowRect(hwnd, out var r))
            return false;

        bounds = new System.Windows.Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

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
