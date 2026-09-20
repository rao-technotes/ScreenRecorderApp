using System.Windows;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace ScreenRecorderApp;

public static class ScreenCapture
{
    /// <summary>Grabs a rectangle of the desktop (physical pixels), optionally scaled down to <paramref name="outputWidth"/>.</summary>
    public static BitmapSource? Capture(int left, int top, int width, int height, int? outputWidth = null)
    {
        if (width <= 0 || height <= 0)
            return null;

        using var full = new Drawing.Bitmap(width, height);
        using (var g = Drawing.Graphics.FromImage(full))
            g.CopyFromScreen(left, top, 0, 0, full.Size);

        Drawing.Bitmap? scaled = null;
        try
        {
            var bitmap = full;
            if (outputWidth is int w && w < width)
            {
                scaled = new Drawing.Bitmap(full, w, Math.Max(1, w * height / width));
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

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
