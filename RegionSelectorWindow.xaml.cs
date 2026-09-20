using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenRecorderApp;

/// <summary>
/// Full-screen overlay on one monitor showing a frozen screenshot; the user drags a rectangle on it.
/// <see cref="Selection"/> comes back in that monitor's own pixel coordinates.
/// </summary>
public partial class RegionSelectorWindow : Window
{
    private const int MinimumSize = 32;

    private readonly MonitorInfo _monitor;
    private readonly BitmapSource _backdrop;
    private Point? _dragStart;
    private Rect _current;

    public Int32Rect? Selection { get; private set; }

    public RegionSelectorWindow(MonitorInfo monitor, BitmapSource backdrop)
    {
        InitializeComponent();
        _monitor = monitor;
        _backdrop = backdrop;
        Backdrop.Source = backdrop;

        // Place by physical pixels: WPF's own Left/Top/Width/Height are DPI-scaled and drift on mixed-DPI setups.
        SourceInitialized += (_, _) => PlaceOnMonitor();
        Loaded += (_, _) =>
        {
            PlaceOnMonitor();
            UpdateDim(Rect.Empty);
            Activate();
        };
        SizeChanged += (_, _) => UpdateDim(_dragStart is null ? Rect.Empty : _current);
    }

    private void PlaceOnMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowPos(hwnd, new IntPtr(-1), _monitor.Left, _monitor.Top, _monitor.Width, _monitor.Height, 0x0040);
    }

    /// <summary>Screenshot pixels per WPF unit; the image is stretched to fill the window, so this is DPI-independent.</summary>
    private double PixelsPerUnit => _backdrop.PixelWidth / Math.Max(1, ActualWidth);

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _current = new Rect(_dragStart.Value, new Size(0, 0));
        CaptureMouse();
        Hint.Visibility = Visibility.Collapsed;
        UpdateSelectionVisuals();
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not Point start)
            return;

        var p = e.GetPosition(this);
        _current = new Rect(
            new Point(Math.Max(0, Math.Min(start.X, p.X)), Math.Max(0, Math.Min(start.Y, p.Y))),
            new Point(Math.Min(ActualWidth, Math.Max(start.X, p.X)), Math.Min(ActualHeight, Math.Max(start.Y, p.Y))));
        UpdateSelectionVisuals();
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is null)
            return;

        ReleaseMouseCapture();
        _dragStart = null;

        double scale = PixelsPerUnit;
        int x = (int)Math.Round(_current.X * scale);
        int y = (int)Math.Round(_current.Y * scale);
        // H.264 needs even dimensions.
        int width = (int)Math.Round(_current.Width * scale) & ~1;
        int height = (int)Math.Round(_current.Height * scale) & ~1;

        if (width < MinimumSize || height < MinimumSize)
        {
            // Too small to be intentional: let the user try again instead of closing.
            _current = Rect.Empty;
            UpdateSelectionVisuals();
            Hint.Visibility = Visibility.Visible;
            return;
        }

        Selection = new Int32Rect(x, y, width, height);
        DialogResult = true;
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e) => Cancel();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Cancel();
    }

    private void Cancel()
    {
        Selection = null;
        DialogResult = false;
    }

    private void UpdateSelectionVisuals()
    {
        UpdateDim(_current);

        if (_current.IsEmpty || _current.Width <= 0 || _current.Height <= 0)
        {
            SelectionBorder.Visibility = SizeBadge.Visibility = Visibility.Collapsed;
            return;
        }

        SelectionBorder.Visibility = SizeBadge.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionBorder, _current.X);
        Canvas.SetTop(SelectionBorder, _current.Y);
        SelectionBorder.Width = _current.Width;
        SelectionBorder.Height = _current.Height;

        double scale = PixelsPerUnit;
        SizeText.Text = $"{(int)Math.Round(_current.Width * scale) & ~1} × {(int)Math.Round(_current.Height * scale) & ~1}";
        Canvas.SetLeft(SizeBadge, _current.X);
        Canvas.SetTop(SizeBadge, Math.Max(0, _current.Y - 30));
    }

    /// <summary>Darkens everything except the selection, so the chosen area shows at full brightness.</summary>
    private void UpdateDim(Rect selection)
    {
        var whole = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight));
        Dim.Data = selection.IsEmpty || selection.Width <= 0 || selection.Height <= 0
            ? whole
            : new CombinedGeometry(GeometryCombineMode.Exclude, whole, new RectangleGeometry(selection));
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
