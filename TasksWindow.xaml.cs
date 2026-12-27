using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ScreenRecorderApp;

/// <summary>Where background recordings are queued and watched. Closing it does not stop them.</summary>
public partial class TasksWindow : Window
{
    private readonly BackgroundJobManager _manager;
    private readonly DispatcherTimer _summaryTimer;

    public TasksWindow(BackgroundJobManager manager)
    {
        InitializeComponent();
        _manager = manager;

        ParallelComboBox.ItemsSource = Enumerable.Range(1, 8).ToList();
        ParallelComboBox.SelectedItem = Math.Clamp(manager.MaxParallel, 1, 8);
        FolderTextBox.Text = BackgroundJobManager.DefaultOutputFolder;
        JobsListBox.ItemsSource = manager.Jobs;

        _summaryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _summaryTimer.Tick += (_, _) => UpdateSummary();
        _summaryTimer.Start();
        UpdateSummary();

        SourceInitialized += (_, _) =>
        {
            if (FindResource("MaterialDesign.Brush.Primary.Dark") is SolidColorBrush brush)
                TitleBarHelper.Apply(this, brush.Color);
        };
        Closed += (_, _) => _summaryTimer.Stop();
    }

    private void UpdateSummary()
    {
        var jobs = _manager.Jobs;
        if (jobs.Count == 0)
        {
            SummaryTextBlock.Text = "No background recordings yet";
            return;
        }

        var parts = new List<string>();
        void Add(int n, string label)
        {
            if (n > 0)
                parts.Add($"{n} {label}");
        }

        Add(jobs.Count(j => j.State == JobState.Recording), "recording");
        Add(jobs.Count(j => j.State is JobState.Starting or JobState.Finishing), "starting or saving");
        Add(jobs.Count(j => j.State == JobState.Queued), "queued");
        Add(jobs.Count(j => j.State == JobState.Completed), "done");
        Add(jobs.Count(j => j.State == JobState.Stopped), "stopped");
        Add(jobs.Count(j => j.State == JobState.Failed), "failed");
        Add(jobs.Count(j => j.State == JobState.Cancelled), "cancelled");
        SummaryTextBlock.Text = string.Join("  ·  ", parts);
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var links = new List<Uri>();
        var rejected = new List<string>();

        foreach (var token in LinksTextBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (BrowserWindow.TryNormalizeUrl(token, out var uri))
            {
                if (!links.Contains(uri))
                    links.Add(uri);
            }
            else
            {
                rejected.Add(token);
            }
        }

        if (rejected.Count > 0)
        {
            MessageBox.Show(this,
                "These aren't valid web addresses, so nothing was added:\n\n" + string.Join("\n", rejected.Take(8)),
                "Background recordings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (links.Count == 0)
        {
            MessageBox.Show(this, "Paste at least one link first, one per line.", "Background recordings",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool share = ShareSignInCheckBox.IsChecked == true;
        if (share && _manager.SessionBrowser?.Invoke() is null)
        {
            MessageBox.Show(this,
                "To reuse a sign-in, open the Web session window in the recorder first, sign in there, and leave it open.\n\n" +
                "Or untick the option to record without a sign-in.",
                "Background recordings", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string folder = FolderTextBox.Text.Trim();
        if (folder.Length == 0)
            folder = BackgroundJobManager.DefaultOutputFolder;

        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Can't use that folder:\n{ex.Message}", "Background recordings",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int maxMinutes = int.TryParse(MaxMinutesTextBox.Text, out int m) ? Math.Max(0, m) : 0;

        AddButton.IsEnabled = false;
        try
        {
            await _manager.AddAsync(links, folder, maxMinutes, share);
            LinksTextBox.Clear();
            UpdateSummary();
        }
        finally
        {
            AddButton.IsEnabled = true;
        }
    }

    /// <summary>Reads the page named in the box, lets the user tick the lessons, and puts the ticked links in the box.</summary>
    private async void FindLinksButton_Click(object sender, RoutedEventArgs e)
    {
        var first = LinksTextBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is null || !BrowserWindow.TryNormalizeUrl(first, out var page))
        {
            MessageBox.Show(this, "Type or paste the address of the page that lists the videos in the box first, then press this button.",
                "Find links", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool share = ShareSignInCheckBox.IsChecked == true;
        if (share && _manager.SessionBrowser?.Invoke() is null)
        {
            MessageBox.Show(this, "Open the Web session window and sign in first, or untick the sign-in option.",
                "Find links", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string previousHint = HintTextBlock.Text;
        FindLinksButton.IsEnabled = false;
        AddButton.IsEnabled = false;
        HintTextBlock.Text = "Reading the page and its links… this can take up to a minute.";

        try
        {
            IReadOnlyList<CookieSnapshot>? cookies = null;
            if (share && _manager.SessionBrowser?.Invoke() is BrowserWindow session)
                cookies = await session.GetCookiesAsync();

            var result = await LinkFinder.FindAsync(page, cookies, CancellationToken.None);

            var picker = new LinkPickerWindow(page, result) { Owner = this };
            if (picker.ShowDialog() == true)
                LinksTextBox.Text = string.Join(Environment.NewLine, picker.Selected.Select(u => u.ToString()));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The page could not be read:\n" + ex.Message, "Find links", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            HintTextBlock.Text = previousHint;
            FindLinksButton.IsEnabled = true;
            AddButton.IsEnabled = true;
        }
    }

    private void ParallelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ParallelComboBox.SelectedItem is int n && _manager is not null)
            _manager.MaxParallel = n;
    }

    private void Digits_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = !e.Text.All(char.IsDigit);

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Save background recordings to", InitialDirectory = FolderTextBox.Text };
        if (dialog.ShowDialog(this) == true)
            FolderTextBox.Text = dialog.FolderName;
    }

    private void StopAllButton_Click(object sender, RoutedEventArgs e) => _manager.StopAll();

    private void ClearButton_Click(object sender, RoutedEventArgs e) => _manager.ClearFinished();

    private static BackgroundJob? JobOf(object sender) => (sender as FrameworkElement)?.DataContext as BackgroundJob;

    private void StopJob_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is BackgroundJob job)
            _manager.Stop(job);
    }

    private void PeekJob_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is BackgroundJob job)
            _manager.TogglePeek(job);
    }

    private void RemoveJob_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is BackgroundJob job)
            _manager.Remove(job);
    }

    private void PlayJob_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender)?.OutputPath is string path && File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void FolderJob_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender)?.OutputPath is string path && File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
}
