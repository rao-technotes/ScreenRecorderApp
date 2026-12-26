using System.Windows;

namespace ScreenRecorderApp;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Background recordings use throw-away browser profiles. If the app was closed before one was deleted
        // (or crashed), clear the leftovers now, off the UI thread. Folders still in use are skipped.
        _ = Task.Run(JobBrowserWindow.SweepStaleProfiles);
    }
}
