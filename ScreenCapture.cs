using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace ScreenRecorderApp;

public static class ScreenCapture
{
    private const uint PrintWindowRenderFullContent = 2;

    /// <summary>Grabs a rectangle of the desktop (physical pixels), optionally scaled down to <paramref name="outputWidth"/>.</summary>
    public static BitmapSource? Capture(int left, int top, int width, int height, int? outputWidth = null)
    {
        if (width <= 0 || height <= 0)
            return null;

        using var full = new Drawing.Bitmap(width, height);
        using (var g = Drawing.Graphics.FromImage(full))
            g.CopyFromScreen(left, top, 0, 0, full.Size);

        return ToBitmapSource(full, outputWidth);
    }

    /// <summary>
    /// Renders one window's own content, even when other windows cover it. Null if it is minimized or gone.
    /// </summary>
    public static BitmapSource? CaptureWindow(IntPtr hwnd, int? outputWidth = null)
    {
        if (!MonitorHelper.TryGetWindowBounds(hwnd, out var bounds))
            return null;

        using var full = new Drawing.Bitmap(bounds.Width, bounds.Height);
        using (var g = Drawing.Graphics.FromImage(full))
        {
            IntPtr dc = g.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, dc, PrintWindowRenderFullContent))
                    return null;
            }
            finally
            {
                g.ReleaseHdc(dc);
            }
        }

        return ToBitmapSource(full, outputWidth);
    }

    private static BitmapSource ToBitmapSource(Drawing.Bitmap full, int? outputWidth)
    {
        Drawing.Bitmap? scaled = null;
        try
        {
            var bitmap = full;
            if (outputWidth is int w && w < full.Width)
            {
                scaled = new Drawing.Bitmap(full, w, Math.Max(1, w * full.Height / full.Width));
                bitmap = scaled;
            }

            IntPtr hBitmap = bitmap.GetHbitmap();
            try
            {
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
}
