using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using ScreenRecorderLib;
using Drawing = System.Drawing;

namespace ScreenRecorderApp;

public partial class MainWindow : Window
{
    private Recorder? _recorder;
    private readonly DispatcherTimer _elapsedTimer;
    private readonly DispatcherTimer _previewTimer;
    private readonly PaletteHelper _paletteHelper = new();
    private readonly List<MonitorInfo> _monitors = MonitorHelper.GetMonitors();
    private DateTime _recordingStarted;
    private string _outputPath = string.Empty;

    public MainWindow()
    {
        InitializeComponent();

        _outputPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            $"Recording-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
        OutputPathTextBox.Text = _outputPath;

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) =>
            ElapsedTextBlock.Text = (DateTime.Now - _recordingStarted).ToString(@"hh\:mm\:ss");

        ScreenComboBox.ItemsSource = _monitors;
        ScreenComboBox.SelectedIndex = Math.Max(0, _monitors.FindIndex(m => m.Label.Contains("(main)")));

        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _previewTimer.Tick += (_, _) => UpdatePreview();
        _previewTimer.Start();

        HighlightSelectedSwatch((Button)SwatchPanel.Children[0]);

        SourceInitialized += (_, _) =>
        {
            ApplyTitleBarTheme();
            MonitorHelper.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
        };
        StateChanged += (_, _) => MaximizeRestoreIcon.Kind = WindowState == WindowState.Maximized
            ? PackIconKind.WindowRestore
            : PackIconKind.WindowMaximize;
    }

    private void ScreenComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (ScreenComboBox.SelectedItem is not MonitorInfo monitor || WindowState == WindowState.Minimized)
            return;

        int previewWidth = 480;
        int previewHeight = Math.Max(1, previewWidth * monitor.Height / monitor.Width);

        using var full = new Drawing.Bitmap(monitor.Width, monitor.Height);
        using (var g = Drawing.Graphics.FromImage(full))
            g.CopyFromScreen(monitor.Left, monitor.Top, 0, 0, full.Size);

        using var scaled = new Drawing.Bitmap(full, previewWidth, previewHeight);
        IntPtr hBitmap = scaled.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            PreviewImage.Source = source;
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private RecorderOptions BuildRecorderOptions()
    {
        var monitor = (MonitorInfo)ScreenComboBox.SelectedItem;

        var audioSources = new List<AudioSourceBase>();
        if (SystemAudioCheckBox.IsChecked == true)
        {
            var devices = Recorder.GetSystemAudioLoopbackDevices();
            var device = devices.FirstOrDefault(d => d.IsDefaultDevice) ?? devices.FirstOrDefault();
            if (device is not null)
                audioSources.Add(new LoopbackAudioSource { DeviceName = device.DeviceName });
        }
        if (MicrophoneCheckBox.IsChecked == true)
        {
            var devices = Recorder.GetSystemAudioCaptureDevices();
            var device = devices.FirstOrDefault(d => d.IsDefaultDevice) ?? devices.FirstOrDefault();
            if (device is not null)
                audioSources.Add(new CaptureAudioSource { DeviceName = device.DeviceName });
        }

        return new RecorderOptions
        {
            SourceOptions = new SourceOptions
            {
                RecordingSources = new List<RecordingSourceBase> { new DisplayRecordingSource(monitor.DeviceName) }
            },
            AudioOptions = new AudioOptions
            {
                IsAudioEnabled = audioSources.Count > 0,
                AudioSources = audioSources
            }
        };
    }

    private void SetRecordingControlsEnabled(bool idle)
    {
        StartButton.IsEnabled = idle;
        BrowseButton.IsEnabled = idle;
        ScreenComboBox.IsEnabled = idle;
        SystemAudioCheckBox.IsEnabled = idle;
        MicrophoneCheckBox.IsEnabled = idle;
        PauseButton.IsEnabled = !idle;
        StopButton.IsEnabled = !idle;
        if (idle)
            PauseButton.Content = "PAUSE";
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void DarkModeToggle_Toggled(object sender, RoutedEventArgs e)
    {
        Theme theme = _paletteHelper.GetTheme();
        theme.SetBaseTheme(DarkModeToggle.IsChecked == true ? BaseTheme.Dark : BaseTheme.Light);
        _paletteHelper.SetTheme(theme);

        ApplyTitleBarTheme();
    }

    private void SwatchButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Background: SolidColorBrush brush } button)
            return;

        Theme theme = _paletteHelper.GetTheme();
        theme.SetPrimaryColor(brush.Color);
        _paletteHelper.SetTheme(theme);

        HighlightSelectedSwatch(button);
        ApplyTitleBarTheme();
    }

    private void ApplyTitleBarTheme()
    {
        if (FindResource("MaterialDesign.Brush.Primary.Dark") is SolidColorBrush brush)
            TitleBarHelper.Apply(this, brush.Color);
    }

    private void HighlightSelectedSwatch(Button selected)
    {
        foreach (var button in SwatchPanel.Children.OfType<Button>())
            button.BorderBrush = Brushes.Transparent;

        selected.BorderBrush = (Brush)FindResource("MaterialDesignBody");
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "MP4 video|*.mp4",
            FileName = Path.GetFileName(_outputPath),
            InitialDirectory = Path.GetDirectoryName(_outputPath)
        };

        if (dialog.ShowDialog() == true)
        {
            _outputPath = dialog.FileName;
            OutputPathTextBox.Text = _outputPath;
        }
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        var directory = Path.GetDirectoryName(_outputPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        try
        {
            _recorder = Recorder.CreateRecorder(BuildRecorderOptions());
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not start recording:\n{ex.Message}", "Recording Failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _recorder.OnStatusChanged += Recorder_OnStatusChanged;
        _recorder.OnRecordingFailed += Recorder_OnRecordingFailed;
        _recorder.OnRecordingComplete += Recorder_OnRecordingComplete;

        _recorder.Record(_outputPath);

        _recordingStarted = DateTime.Now;
        _elapsedTimer.Start();

        SetRecordingControlsEnabled(idle: false);
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder is null)
            return;

        if (PauseButton.Content as string == "PAUSE")
        {
            _recorder.Pause();
            _elapsedTimer.Stop();
            PauseButton.Content = "RESUME";
        }
        else
        {
            _recorder.Resume();
            _elapsedTimer.Start();
            PauseButton.Content = "PAUSE";
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _recorder?.Stop();
        _elapsedTimer.Stop();

        SetRecordingControlsEnabled(idle: true);
    }

    private void Recorder_OnStatusChanged(object? sender, RecordingStatusEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            StatusTextBlock.Text = e.Status.ToString();
            StatusIndicator.Fill = e.Status switch
            {
                RecorderStatus.Recording => Brushes.Red,
                RecorderStatus.Paused => Brushes.Orange,
                RecorderStatus.Finishing => Brushes.Orange,
                _ => Brushes.Gray
            };
        });
    }

    private void Recorder_OnRecordingComplete(object? sender, RecordingCompleteEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            StatusTextBlock.Text = "Idle";
            StatusIndicator.Fill = Brushes.Gray;
            ElapsedTextBlock.Text = "00:00:00";
            MessageBox.Show(this, $"Recording saved to:\n{e.FilePath}", "Recording Complete",
                MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private void Recorder_OnRecordingFailed(object? sender, RecordingFailedEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            _elapsedTimer.Stop();
            StatusTextBlock.Text = "Idle";
            StatusIndicator.Fill = Brushes.Gray;

            SetRecordingControlsEnabled(idle: true);

            MessageBox.Show(this, $"Recording failed:\n{e.Error}", "Recording Failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        });
    }
}
