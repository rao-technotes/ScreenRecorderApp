using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using ScreenRecorderLib;

namespace ScreenRecorderApp;

public partial class MainWindow : Window
{
    private Recorder? _recorder;
    private readonly DispatcherTimer _elapsedTimer;
    private readonly PaletteHelper _paletteHelper = new();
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

        HighlightSelectedSwatch((Button)SwatchPanel.Children[0]);

        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        StateChanged += (_, _) => MaximizeRestoreIcon.Kind = WindowState == WindowState.Maximized
            ? PackIconKind.WindowRestore
            : PackIconKind.WindowMaximize;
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

        _recorder = Recorder.CreateRecorder();
        _recorder.OnStatusChanged += Recorder_OnStatusChanged;
        _recorder.OnRecordingFailed += Recorder_OnRecordingFailed;
        _recorder.OnRecordingComplete += Recorder_OnRecordingComplete;

        _recorder.Record(_outputPath);

        _recordingStarted = DateTime.Now;
        _elapsedTimer.Start();

        StartButton.IsEnabled = false;
        BrowseButton.IsEnabled = false;
        PauseButton.IsEnabled = true;
        StopButton.IsEnabled = true;
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder is null)
            return;

        if (PauseButton.Content as string == "Pause")
        {
            _recorder.Pause();
            _elapsedTimer.Stop();
            PauseButton.Content = "Resume";
        }
        else
        {
            _recorder.Resume();
            _elapsedTimer.Start();
            PauseButton.Content = "Pause";
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _recorder?.Stop();
        _elapsedTimer.Stop();

        StartButton.IsEnabled = true;
        BrowseButton.IsEnabled = true;
        PauseButton.IsEnabled = false;
        PauseButton.Content = "Pause";
        StopButton.IsEnabled = false;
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

            StartButton.IsEnabled = true;
            BrowseButton.IsEnabled = true;
            PauseButton.IsEnabled = false;
            PauseButton.Content = "Pause";
            StopButton.IsEnabled = false;

            MessageBox.Show(this, $"Recording failed:\n{e.Error}", "Recording Failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        });
    }
}
