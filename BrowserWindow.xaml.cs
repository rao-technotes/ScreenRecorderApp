using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ScreenRecorderApp;

/// <summary>
/// A plain browser window for recording web sessions. The user signs in and passes any "I'm not a robot"
/// checks by hand; the profile lives in %LocalAppData% so the login survives between runs.
/// </summary>
public partial class BrowserWindow : Window
{
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public BrowserWindow(string url)
    {
        InitializeComponent();

        WebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenRecorderApp", "WebView2")
        };

        Loaded += async (_, _) =>
        {
            try
            {
                await WebView.EnsureCoreWebView2Async();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "The browser component (Microsoft Edge WebView2 Runtime) could not start:\n" + ex.Message,
                    "Session browser", MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
                return;
            }

            WebView.CoreWebView2.DocumentTitleChanged += (_, _) => Title = $"Session — {WebView.CoreWebView2.DocumentTitle}";
            WebView.CoreWebView2.SourceChanged += (_, _) => AddressBox.Text = WebView.CoreWebView2.Source;
            WebView.CoreWebView2.HistoryChanged += (_, _) =>
            {
                BackButton.IsEnabled = WebView.CanGoBack;
                ForwardButton.IsEnabled = WebView.CanGoForward;
            };

            Navigate(url);
        };
    }

    /// <summary>
    /// Copies this browser's cookies into memory so background recordings can reuse the sign-in. Nothing is written to disk.
    /// </summary>
    public async Task<List<CookieSnapshot>> GetCookiesAsync()
    {
        if (WebView.CoreWebView2 is null)
            return new List<CookieSnapshot>();

        var all = await WebView.CoreWebView2.CookieManager.GetCookiesAsync(null);
        return all.Select(c => new CookieSnapshot(
            c.Name, c.Value, c.Domain, c.Path, c.Expires, c.IsSession, c.IsHttpOnly, c.IsSecure, c.SameSite)).ToList();
    }

    /// <summary>Accepts "youtube.com/..." as well as full links, but only ever navigates to http(s).</summary>
    public static bool TryNormalizeUrl(string input, out Uri uri)
    {
        uri = null!;
        input = input.Trim();
        if (input.Length == 0)
            return false;

        if (!input.Contains("://"))
            input = "https://" + input;

        if (!Uri.TryCreate(input, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            return false;

        uri = parsed;
        return true;
    }

    public void Navigate(string input)
    {
        if (WebView.CoreWebView2 is null)
            return;

        if (TryNormalizeUrl(input, out var uri))
            WebView.CoreWebView2.Navigate(uri.ToString());
        else
            MessageBox.Show(this, "Enter a valid web address (http or https).", "Session browser",
                MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => WebView.GoBack();

    private void ForwardButton_Click(object sender, RoutedEventArgs e) => WebView.GoForward();

    private void ReloadButton_Click(object sender, RoutedEventArgs e) => WebView.Reload();

    private void GoButton_Click(object sender, RoutedEventArgs e) => Navigate(AddressBox.Text);

    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            Navigate(AddressBox.Text);
    }
}
