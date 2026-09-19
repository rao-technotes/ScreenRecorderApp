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
using NAudio.CoreAudioApi;
using NAudio.Wave;
using ScreenRecorderLib;
using Drawing = System.Drawing;

namespace ScreenRecorderApp;

public partial class MainWindow : Window
{
    private Recorder? _recorder;
    private readonly DispatcherTimer _elapsedTimer;
    private readonly DispatcherTimer _previewTimer;
    private readonly DispatcherTimer _audioWatchTimer;
    private readonly DispatcherTimer _meterTimer;
    private readonly MMDeviceEnumerator _deviceEnumerator = new();
    private AudioDevices _audioDevices = new(null, null, null, null);
    private MMDevice? _loopbackMeterDevice;
    private MMDevice? _captureMeterDevice;
    private WasapiCapture? _micMeterStream;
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

        _audioWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _audioWatchTimer.Tick += (_, _) => CheckAudioDevices();
        _audioDevices = GetDefaultAudioDevices();
        UpdateAudioCaption();
        _audioWatchTimer.Start();

        _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _meterTimer.Tick += (_, _) => UpdateLevelMeters();
        RefreshMeterDevices();
        _meterTimer.Start();

        HighlightSelectedSwatch((Button)SwatchPanel.Children[0]);

        SourceInitialized += (_, _) => ApplyTitleBarTheme();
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

    private sealed record AudioDevices(string? LoopbackName, string? LoopbackLabel, string? CaptureName, string? CaptureLabel);

    /// <summary>Resolves whatever Windows currently has as the default playback and microphone devices.</summary>
    private static AudioDevices GetDefaultAudioDevices()
    {
        var loopbacks = Recorder.GetSystemAudioLoopbackDevices();
        var captures = Recorder.GetSystemAudioCaptureDevices();
        var loopback = loopbacks.FirstOrDefault(d => d.IsDefaultDevice) ?? loopbacks.FirstOrDefault();
        var capture = captures.FirstOrDefault(d => d.IsDefaultDevice) ?? captures.FirstOrDefault();
        return new AudioDevices(loopback?.DeviceName, loopback?.FriendlyName, capture?.DeviceName, capture?.FriendlyName);
    }

    private List<AudioSourceBase> BuildAudioSources(AudioDevices devices)
    {
        var sources = new List<AudioSourceBase>();
        if (SystemAudioCheckBox.IsChecked == true && devices.LoopbackName is not null)
            sources.Add(new LoopbackAudioSource { DeviceName = devices.LoopbackName });
        if (MicrophoneCheckBox.IsChecked == true && devices.CaptureName is not null)
            sources.Add(new CaptureAudioSource { DeviceName = devices.CaptureName });
        return sources;
    }

    private void UpdateAudioCaption()
    {
        var parts = new List<string>();
        if (SystemAudioCheckBox.IsChecked == true)
            parts.Add($"System: {_audioDevices.LoopbackLabel ?? "no device"}");
        if (MicrophoneCheckBox.IsChecked == true)
            parts.Add($"Mic: {_audioDevices.CaptureLabel ?? "no device"}");
        AudioDevicesTextBlock.Text = parts.Count > 0 ? string.Join('\n', parts) : "Audio off";

        SystemMeterLabel.Visibility = SystemLevelBar.Visibility =
            SystemAudioCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        MicMeterLabel.Visibility = MicLevelBar.Visibility =
            MicrophoneCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RefreshMeterDevices();
    }

    private void RefreshMeterDevices()
    {
        _loopbackMeterDevice?.Dispose();
        _captureMeterDevice?.Dispose();
        _loopbackMeterDevice = OpenMeterDevice(_audioDevices.LoopbackName, DataFlow.Render);
        _captureMeterDevice = OpenMeterDevice(_audioDevices.CaptureName, DataFlow.Capture);
        RestartMicMeterStream();
    }

    /// <summary>
    /// Windows reports a microphone's peak level only while a stream is open on it, so hold one open (shared mode,
    /// data discarded) for as long as the Microphone box is ticked. Render endpoints need no stream.
    /// </summary>
    private void RestartMicMeterStream()
    {
        if (_micMeterStream is not null)
        {
            try { _micMeterStream.StopRecording(); } catch (Exception) { }
            _micMeterStream.Dispose();
            _micMeterStream = null;
        }

        if (MicrophoneCheckBox.IsChecked != true || _captureMeterDevice is null)
            return;

        try
        {
            _micMeterStream = new WasapiCapture(_captureMeterDevice);
            _micMeterStream.DataAvailable += (_, _) => { };
            _micMeterStream.StartRecording();
        }
        catch (Exception)
        {
            _micMeterStream?.Dispose(); // e.g. microphone access blocked in Windows privacy settings
            _micMeterStream = null;
        }
    }

    private MMDevice? OpenMeterDevice(string? deviceId, DataFlow flow)
    {
        try
        {
            return deviceId is null
                ? _deviceEnumerator.GetDefaultAudioEndpoint(flow, Role.Console)
                : _deviceEnumerator.GetDevice(deviceId);
        }
        catch (Exception)
        {
            return null; // device unplugged between enumeration and open; the next device change refreshes it
        }
    }

    /// <summary>Maps a 0..1 peak sample to a 0..1 bar length on a -60 dB..0 dB scale, so quiet sounds are still visible.</summary>
    private static double PeakToBarValue(float peak) =>
        peak <= 0f ? 0 : Math.Clamp((20 * Math.Log10(peak) + 60) / 60, 0, 1);

    private static void SetMeter(ProgressBar bar, MMDevice? device)
    {
        double target = 0;
        try
        {
            if (device is not null)
                target = PeakToBarValue(device.AudioMeterInformation.MasterPeakValue);
        }
        catch (Exception)
        {
            // device went away; show silence until the watcher swaps in the new default
        }

        // Rise instantly, fall gradually so short blips stay visible.
        bar.Value = target > bar.Value ? target : Math.Max(target, bar.Value - 0.06);
    }

    private void UpdateLevelMeters()
    {
        if (SystemLevelBar.Visibility == Visibility.Visible)
            SetMeter(SystemLevelBar, _loopbackMeterDevice);
        if (MicLevelBar.Visibility == Visibility.Visible)
            SetMeter(MicLevelBar, _captureMeterDevice);
    }

    private void AudioCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        // Checked fires while InitializeComponent is still applying IsChecked="True", before later controls exist.
        if (IsInitialized)
            UpdateAudioCaption();
    }

    /// <summary>Follows changes to the Windows default devices, re-pointing a running recording at the new ones.</summary>
    private void CheckAudioDevices()
    {
        var devices = GetDefaultAudioDevices();
        if (devices == _audioDevices)
            return;

        _audioDevices = devices;
        UpdateAudioCaption();

        if (_recorder?.Status is not (RecorderStatus.Recording or RecorderStatus.Paused))
            return;

        var options = new DynamicAudioOptions { AudioSources = BuildAudioSources(devices) };
        if (!_recorder.GetDynamicOptionsBuilder().SetDynamicAudioOptions(options).Apply())
            AudioDevicesTextBlock.Text += "\n(could not switch audio device)";
    }

    private RecorderOptions BuildRecorderOptions()
    {
        var monitor = (MonitorInfo)ScreenComboBox.SelectedItem;

        _audioDevices = GetDefaultAudioDevices();
        UpdateAudioCaption();
        var audioSources = BuildAudioSources(_audioDevices);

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

        // Keep the recorder out of the video while recording, but let screenshots see it the rest of the time.
        MonitorHelper.SetExcludedFromCapture(new WindowInteropHelper(this).Handle, excluded: !idle);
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

        // Hide the window before the first frame so it never appears in the video.
        MonitorHelper.SetExcludedFromCapture(new WindowInteropHelper(this).Handle, excluded: true);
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
