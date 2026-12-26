using System.Diagnostics;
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

        _outputPath = NewDefaultOutputPath();
        OutputPathTextBox.Text = _outputPath;

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) =>
        {
            var elapsed = DateTime.Now - _recordingStarted;
            ElapsedTextBlock.Text = elapsed.ToString(@"hh\:mm\:ss");
            CheckAutoStop(elapsed);
        };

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

    private enum CaptureMode { Screen, Area, App, Web }

    private CaptureMode Mode =>
        AreaModeRadio.IsChecked == true ? CaptureMode.Area :
        AppModeRadio.IsChecked == true ? CaptureMode.App :
        WebModeRadio.IsChecked == true ? CaptureMode.Web : CaptureMode.Screen;

    private Int32Rect? _region;          // selected area, in pixels relative to _regionDevice's monitor
    private string? _regionDevice;
    private BrowserWindow? _browserWindow;

    private List<WindowInfo> _windows = new();
    private IntPtr _launchedWindow;           // a window that appeared after LAUNCH; the only one "close when done" may close
    private IntPtr _recordedWindow;           // the window being recorded (App mode)
    private TimeSpan? _stopAfter;             // auto-stop limit captured when recording starts
    private string? _stopReason;
    private bool _outputPathIsCustom;

    private void ScreenComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // An area belongs to the screen it was drawn on.
        if (_region is not null && (ScreenComboBox.SelectedItem as MonitorInfo)?.DeviceName != _regionDevice)
        {
            _region = null;
            _regionDevice = null;
            UpdateAreaText();
        }

        UpdatePreview();
    }

    private void CaptureMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
            return;

        var mode = Mode;
        ScreenPanel.Visibility = mode is CaptureMode.Screen or CaptureMode.Area ? Visibility.Visible : Visibility.Collapsed;
        AreaPanel.Visibility = mode == CaptureMode.Area ? Visibility.Visible : Visibility.Collapsed;
        AppPanel.Visibility = mode == CaptureMode.App ? Visibility.Visible : Visibility.Collapsed;
        WebPanel.Visibility = mode == CaptureMode.Web ? Visibility.Visible : Visibility.Collapsed;

        if (mode == CaptureMode.App)
            RefreshWindows();

        UpdateAudioCaption();
        UpdatePreview();
    }

    private void UpdateAreaText() =>
        AreaTextBlock.Text = _region is Int32Rect r
            ? $"{r.Width} × {r.Height} at ({r.X}, {r.Y})"
            : "No area selected — whole screen";

    private async void SelectAreaButton_Click(object sender, RoutedEventArgs e)
    {
        if (ScreenComboBox.SelectedItem is not MonitorInfo monitor)
            return;

        // Get the recorder out of the way so it isn't in the frozen screenshot the area is drawn on.
        _previewTimer.Stop();
        Hide();
        await Task.Delay(250);

        var backdrop = ScreenCapture.Capture(monitor.Left, monitor.Top, monitor.Width, monitor.Height);
        Int32Rect? selection = null;
        if (backdrop is not null)
        {
            var selector = new RegionSelectorWindow(monitor, backdrop);
            selector.ShowDialog();
            selection = selector.Selection;
        }

        Show();
        Activate();
        _previewTimer.Start();

        if (selection is not null)
        {
            _region = selection;
            _regionDevice = monitor.DeviceName;
            UpdateAreaText();
            UpdatePreview();
        }
    }

    private void UrlTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
            OpenSessionButton_Click(sender, e);
    }

    private void OpenSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!BrowserWindow.TryNormalizeUrl(UrlTextBox.Text, out _))
        {
            MessageBox.Show(this, "Paste a valid web address (for example a YouTube or meeting link).",
                "Web session", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_browserWindow is null)
        {
            _browserWindow = new BrowserWindow(UrlTextBox.Text);
            _browserWindow.Closed += (_, _) =>
            {
                _browserWindow = null;
                SessionTextBlock.Text = "Session window closed. Press OPEN to start another.";
                UpdatePreview();
            };
            _browserWindow.Show();
        }
        else
        {
            _browserWindow.Navigate(UrlTextBox.Text);
            if (_browserWindow.WindowState == WindowState.Minimized)
                _browserWindow.WindowState = WindowState.Normal;
            _browserWindow.Activate();
        }

        SessionTextBlock.Text = "Session window is open. Sign in / pass any verification there, then press START.";
    }

    private WindowInfo? SelectedWindow => WindowComboBox.SelectedItem as WindowInfo;

    private void RefreshWindows()
    {
        var selected = SelectedWindow?.Handle;
        _windows = WindowHelper.GetOpenWindows();
        WindowComboBox.ItemsSource = _windows;
        WindowComboBox.SelectedItem = _windows.FirstOrDefault(w => w.Handle == selected);
    }

    private void WindowComboBox_DropDownOpened(object? sender, EventArgs e) => RefreshWindows();

    private void RefreshWindowsButton_Click(object sender, RoutedEventArgs e) => RefreshWindows();

    private void WindowComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
            return;

        UpdateAudioCaption();
        UpdatePreview();
    }

    private void LaunchTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
            LaunchButton_Click(sender, e);
    }

    /// <summary>Starts the app or link, waits for its window to appear, and selects it for recording.</summary>
    private async void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        string target = LaunchTextBox.Text.Trim();
        if (target.Length == 0)
            return;

        var before = WindowHelper.GetOpenWindows().Select(w => w.Handle).ToHashSet();

        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not launch \"{target}\":\n{ex.Message}", "Launch",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        LaunchButton.IsEnabled = false;
        AppStatusTextBlock.Text = "Waiting for the app's window to appear…";

        WindowInfo? found = null;
        for (int i = 0; i < 40 && found is null; i++)
        {
            await Task.Delay(500);
            found = WindowHelper.GetOpenWindows().FirstOrDefault(w => !before.Contains(w.Handle));
        }

        LaunchButton.IsEnabled = true;
        RefreshWindows();

        if (found is null)
        {
            AppStatusTextBlock.Text = "No new window appeared — choose it from the list instead.";
            return;
        }

        WindowComboBox.SelectedItem = _windows.FirstOrDefault(w => w.Handle == found.Handle);
        _launchedWindow = found.Handle;
        CloseAppCheckBox.IsEnabled = true;
        AppStatusTextBlock.Text = $"Launched: {found.Label}. Press START when ready.";
    }

    private void StopAfterTextBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e) =>
        e.Handled = !e.Text.All(char.IsDigit);

    /// <summary>Runs once a second while recording: enforces the time limit and stops if the recorded app went away.</summary>
    private void CheckAutoStop(TimeSpan elapsed)
    {
        if (_stopAfter is TimeSpan limit && elapsed >= limit)
        {
            _stopReason = $"Stopped automatically after {(int)limit.TotalMinutes} minute(s).";
            StopRecording();
            return;
        }

        if (Mode == CaptureMode.App && StopOnExitCheckBox.IsChecked == true &&
            _recordedWindow != IntPtr.Zero && !WindowHelper.Exists(_recordedWindow))
        {
            _stopReason = "Stopped because the recorded app was closed.";
            StopRecording();
        }
    }

    /// <summary>The desktop rectangle (physical pixels) the current mode records, used for the live preview.</summary>
    private bool TryGetCaptureRect(out Int32Rect rect)
    {
        rect = default;
        switch (Mode)
        {
            case CaptureMode.Web:
                return _browserWindow is not null && MonitorHelper.TryGetWindowBounds(_browserWindow.Handle, out rect);

            case CaptureMode.Area when _region is Int32Rect r && ScreenComboBox.SelectedItem is MonitorInfo m:
                rect = new Int32Rect(m.Left + r.X, m.Top + r.Y, r.Width, r.Height);
                return true;

            default:
                if (ScreenComboBox.SelectedItem is not MonitorInfo monitor)
                    return false;
                rect = new Int32Rect(monitor.Left, monitor.Top, monitor.Width, monitor.Height);
                return true;
        }
    }

    private void UpdatePreview()
    {
        if (WindowState == WindowState.Minimized)
            return;

        IntPtr windowHandle = Mode switch
        {
            CaptureMode.App => SelectedWindow?.Handle ?? IntPtr.Zero,
            CaptureMode.Web => _browserWindow?.Handle ?? IntPtr.Zero,
            _ => IntPtr.Zero
        };

        if (Mode is CaptureMode.App or CaptureMode.Web)
        {
            // The window's own pixels, so the preview is right even when the recorder or another window covers it.
            PreviewImage.Source = windowHandle == IntPtr.Zero ? null : ScreenCapture.CaptureWindow(windowHandle, 480);
            return;
        }

        PreviewImage.Source = TryGetCaptureRect(out var rect)
            ? ScreenCapture.Capture(rect.X, rect.Y, rect.Width, rect.Height, 480)
            : null;
    }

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

    /// <summary>The process whose audio alone should be recorded, when "only this app's audio" applies.</summary>
    private WindowInfo? PerAppAudioTarget =>
        Mode == CaptureMode.App && AppAudioCheckBox.IsChecked == true ? SelectedWindow : null;

    private List<AudioSourceBase> BuildAudioSources(AudioDevices devices)
    {
        var sources = new List<AudioSourceBase>();
        if (PerAppAudioTarget is WindowInfo app)
            sources.Add(new ProcessAudioSource { ProcessId = app.ProcessId });
        else if (SystemAudioCheckBox.IsChecked == true && devices.LoopbackName is not null)
            sources.Add(new LoopbackAudioSource { DeviceName = devices.LoopbackName });
        if (MicrophoneCheckBox.IsChecked == true && devices.CaptureName is not null)
            sources.Add(new CaptureAudioSource { DeviceName = devices.CaptureName });
        return sources;
    }

    private void UpdateAudioCaption()
    {
        var parts = new List<string>();
        if (PerAppAudioTarget is WindowInfo app)
            parts.Add($"App only: {app.ProcessName}");
        else if (Mode == CaptureMode.App && AppAudioCheckBox.IsChecked == true)
            parts.Add("App only: pick a window first");
        else if (SystemAudioCheckBox.IsChecked == true)
            parts.Add($"System: {_audioDevices.LoopbackLabel ?? "no device"}");
        if (MicrophoneCheckBox.IsChecked == true)
            parts.Add($"Mic: {_audioDevices.CaptureLabel ?? "no device"}");
        AudioDevicesTextBlock.Text = parts.Count > 0 ? string.Join('\n', parts) : "Audio off";

        // The level meter reads the whole playback device, so it is hidden when only one app's audio is recorded.
        SystemMeterLabel.Visibility = SystemLevelBar.Visibility =
            SystemAudioCheckBox.IsChecked == true && !(Mode == CaptureMode.App && AppAudioCheckBox.IsChecked == true)
                ? Visibility.Visible : Visibility.Collapsed;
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

    private RecordingSourceBase BuildRecordingSource()
    {
        var monitor = (MonitorInfo)ScreenComboBox.SelectedItem;

        switch (Mode)
        {
            case CaptureMode.Area when _region is Int32Rect r:
                return new DisplayRecordingSource(monitor.DeviceName)
                {
                    SourceRect = new ScreenRect(r.X, r.Y, r.Width, r.Height)
                };

            case CaptureMode.Web:
                return new WindowRecordingSource(_browserWindow!.Handle);

            case CaptureMode.App:
                return new WindowRecordingSource(_recordedWindow);

            default:
                return new DisplayRecordingSource(monitor.DeviceName);
        }
    }

    private RecorderOptions BuildRecorderOptions()
    {
        _audioDevices = GetDefaultAudioDevices();
        UpdateAudioCaption();
        var audioSources = BuildAudioSources(_audioDevices);

        return new RecorderOptions
        {
            SourceOptions = new SourceOptions
            {
                RecordingSources = new List<RecordingSourceBase> { BuildRecordingSource() }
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
        ModePanel.IsEnabled = idle;
        SelectAreaButton.IsEnabled = idle;
        UrlTextBox.IsEnabled = idle;
        OpenSessionButton.IsEnabled = idle;
        WindowComboBox.IsEnabled = idle;
        RefreshWindowsButton.IsEnabled = idle;
        LaunchTextBox.IsEnabled = idle;
        LaunchButton.IsEnabled = idle;
        AppAudioCheckBox.IsEnabled = idle;
        StopOnExitCheckBox.IsEnabled = idle;
        CloseAppCheckBox.IsEnabled = idle && _launchedWindow != IntPtr.Zero;
        StopAfterTextBox.IsEnabled = idle;
        SystemAudioCheckBox.IsEnabled = idle;
        MicrophoneCheckBox.IsEnabled = idle;
        PauseButton.IsEnabled = !idle;
        StopButton.IsEnabled = !idle;

        // Keep the recorder out of the video while recording, but let screenshots see it the rest of the time.
        MonitorHelper.SetExcludedFromCapture(new WindowInteropHelper(this).Handle, excluded: !idle);
        if (idle)
            PauseButton.Content = "PAUSE";
    }

    private BackgroundJobManager? _jobs;
    private TasksWindow? _tasksWindow;
    private DispatcherTimer? _badgeTimer;
    private bool _exitAfterJobs;

    private BackgroundJobManager Jobs
    {
        get
        {
            if (_jobs is null)
            {
                _jobs = new BackgroundJobManager { SessionBrowser = () => _browserWindow };

                // The header badge shows how many background recordings are still running or waiting.
                _badgeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _badgeTimer.Tick += (_, _) =>
                {
                    int active = _jobs.ActiveCount;
                    TasksBadge.Badge = active > 0 ? active.ToString() : null;
                };
                _badgeTimer.Start();
            }

            return _jobs;
        }
    }

    private void TasksButton_Click(object sender, RoutedEventArgs e)
    {
        if (_tasksWindow is not null)
        {
            if (_tasksWindow.WindowState == WindowState.Minimized)
                _tasksWindow.WindowState = WindowState.Normal;
            _tasksWindow.Activate();
            return;
        }

        _tasksWindow = new TasksWindow(Jobs) { Owner = this };
        _tasksWindow.Closed += (_, _) => _tasksWindow = null;
        _tasksWindow.Show();
    }

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);

        if (_exitAfterJobs || _jobs is null || _jobs.ActiveCount == 0)
            return;

        e.Cancel = true;
        var answer = MessageBox.Show(this,
            $"{_jobs.ActiveCount} background recording(s) are still running or waiting.\n\n" +
            "Stop them, save what was recorded, and exit?",
            "Background recordings", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        // Let the encoders finish their files first; closing now would cut recordings off mid-write.
        _exitAfterJobs = true;
        IsEnabled = false;
        _jobs.StopAll();
        await _jobs.WaitUntilIdleAsync(TimeSpan.FromSeconds(60));
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _badgeTimer?.Stop();
        _tasksWindow?.Close();
        _browserWindow?.Close();
        base.OnClosed(e);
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
            _outputPathIsCustom = true;
            OutputPathTextBox.Text = _outputPath;
        }
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (Mode == CaptureMode.Area && _region is null)
        {
            MessageBox.Show(this, "Press SELECT AREA and drag over the part of the screen to record.",
                "Area recording", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (Mode == CaptureMode.App)
        {
            if (SelectedWindow is not WindowInfo target || !WindowHelper.Exists(target.Handle))
            {
                MessageBox.Show(this, "Choose an open app window (or launch one) first.",
                    "App window", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // A minimized window has nothing to capture.
            WindowHelper.RestoreIfMinimized(target.Handle);
            _recordedWindow = target.Handle;
        }

        if (Mode == CaptureMode.Web)
        {
            if (_browserWindow is null)
            {
                MessageBox.Show(this, "Paste a link and press OPEN first. Sign in there if needed, then press START.",
                    "Web session", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // A minimized window has nothing to capture.
            if (_browserWindow.WindowState == WindowState.Minimized)
                _browserWindow.WindowState = WindowState.Normal;
        }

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
        _stopReason = null;
        _stopAfter = int.TryParse(StopAfterTextBox.Text, out int minutes) && minutes > 0
            ? TimeSpan.FromMinutes(minutes)
            : null;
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

    private void StopButton_Click(object sender, RoutedEventArgs e) => StopRecording();

    private void StopRecording()
    {
        if (!_elapsedTimer.IsEnabled && _recorder?.Status is not (RecorderStatus.Recording or RecorderStatus.Paused))
            return; // already stopped (e.g. the timer and the button raced)

        _recorder?.Stop();
        _elapsedTimer.Stop();

        // Only ever closes a window this recorder launched itself, and asks nicely (like clicking X).
        if (Mode == CaptureMode.App && CloseAppCheckBox.IsChecked == true &&
            _launchedWindow != IntPtr.Zero && _recordedWindow == _launchedWindow)
        {
            WindowHelper.RequestClose(_launchedWindow);
            _launchedWindow = IntPtr.Zero;
            CloseAppCheckBox.IsChecked = false;
        }

        SetRecordingControlsEnabled(idle: true);

        // A fixed name would make the next recording overwrite this one.
        if (!_outputPathIsCustom)
        {
            _outputPath = NewDefaultOutputPath();
            OutputPathTextBox.Text = _outputPath;
        }
    }

    private static string NewDefaultOutputPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        $"Recording-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");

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
            MessageBox.Show(this, $"Recording saved to:\n{e.FilePath}" + (_stopReason is null ? "" : $"\n\n{_stopReason}"), "Recording Complete",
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
