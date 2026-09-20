using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ScreenRecorderApp;

/// <summary>A top-level app window the user could record, with the process that owns it.</summary>
public sealed record WindowInfo(IntPtr Handle, string Title, int ProcessId, string ProcessName)
{
    public string Label => $"{Title} — {ProcessName}";
}

public static class WindowHelper
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x80;
    private const uint GwOwner = 4;
    private const int DwmwaCloaked = 14;
    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"
    };

    /// <summary>Visible, titled, top-level windows a user would recognise as "an app" (this recorder's own excluded).</summary>
    public static List<WindowInfo> GetOpenWindows()
    {
        var windows = new List<WindowInfo>();
        int ownPid = Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero)
                return true;
            if ((GetWindowLong(hwnd, GwlExStyle) & WsExToolWindow) != 0)
                return true;
            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true; // e.g. suspended UWP windows: visible to Windows, not to the user

            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, title.Capacity);
            if (title.Length == 0)
                return true;

            var className = new StringBuilder(128);
            GetClassName(hwnd, className, className.Capacity);
            if (ShellClasses.Contains(className.ToString()))
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == ownPid)
                return true;

            windows.Add(new WindowInfo(hwnd, title.ToString(), (int)pid, ProcessNameOrUnknown((int)pid)));
            return true;
        }, IntPtr.Zero);

        return windows.OrderBy(w => w.ProcessName, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Title).ToList();
    }

    private static string ProcessNameOrUnknown(int pid)
    {
        try
        {
            return Process.GetProcessById(pid).ProcessName;
        }
        catch (Exception)
        {
            return "unknown"; // exited already, or a protected process we may not inspect
        }
    }

    public static bool Exists(IntPtr hwnd) => IsWindow(hwnd);

    /// <summary>Brings a minimized window back so there is something to capture.</summary>
    public static void RestoreIfMinimized(IntPtr hwnd)
    {
        if (IsIconic(hwnd))
            ShowWindow(hwnd, SwRestore);
    }

    /// <summary>Asks the window to close the way clicking its X would, so the app can prompt to save.</summary>
    public static void RequestClose(IntPtr hwnd) => PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
