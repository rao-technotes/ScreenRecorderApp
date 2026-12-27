using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ScreenRecorderApp;

/// <summary>What the page's main video is doing right now.</summary>
public sealed record PlaybackProbe(bool Found, bool Playing, bool Ended, double Time, double Duration, bool Ad)
{
    public static readonly PlaybackProbe None = new(false, false, false, 0, -1, false);
}

/// <summary>What a probe should do to the page's main video besides looking at it.</summary>
public enum PlaybackAction { Look, Play, Hold }

/// <summary>
/// A cookie lifted from the session browser. This app only holds it in memory; the job's browser may keep it in its
/// own throw-away profile, which is deleted when the job ends.
/// </summary>
public sealed record CookieSnapshot(
    string Name, string Value, string Domain, string Path, DateTime Expires, bool IsSession,
    bool IsHttpOnly, bool IsSecure, CoreWebView2CookieSameSiteKind SameSite);

/// <summary>
/// A browser window that exists only to be recorded. It has its own WebView2 profile (so its own browser process,
/// cookies and audio session), sits far off-screen and out of the taskbar, and is driven by script rather than by hand.
/// </summary>
public partial class JobBrowserWindow : Window
{
    private const int Width1 = 1280, Height1 = 720;
    private const int OffscreenX = -12000, OffscreenY = -12000;

    // Chromium pauses rendering, timers and audio for windows it thinks are hidden or covered. An off-screen window
    // counts as both, and the whole point here is to keep playing while nobody is looking.
    private const string BrowserArguments =
        "--autoplay-policy=no-user-gesture-required " +
        "--disable-features=CalculateNativeWinOcclusion " +
        "--disable-renderer-backgrounding " +
        "--disable-background-timer-throttling " +
        "--disable-backgrounding-occluded-windows";

    private const string ProbeScript = """
        (() => {
          const list = Array.from(document.querySelectorAll('video'))
            .map(v => ({ v, area: v.clientWidth * v.clientHeight }))
            .filter(x => x.area > 0);
          if (!list.length) return { found: false };
          list.sort((a, b) => b.area - a.area);
          const v = list[0].v;
          const ad = !!document.querySelector('.html5-video-player.ad-showing');
          if ('__ACTION__' === 'play' && v.paused && !v.ended) { v.muted = false; v.play().catch(() => {}); }
          if ('__ACTION__' === 'hold') {
            // Freeze the picture while the recorder spins up. A video that has only just begun goes back to its
            // start so the recording doesn't open a few seconds in; one the link started mid-way is left where it is.
            v.pause();
            if (!ad && v.currentTime < 5) v.currentTime = 0;
          }
          return {
            found: true,
            playing: !v.paused && !v.ended && v.readyState > 2,
            ended: v.ended,
            t: v.currentTime,
            dur: isFinite(v.duration) ? v.duration : -1,
            ad: ad
          };
        })()
        """;

    private readonly List<CoreWebView2Frame> _frames = new();
    private readonly string _profileFolder;
    private int _browserPid;

    public JobBrowserWindow(int jobNumber)
    {
        InitializeComponent();

        _profileFolder = Path.Combine(JobsRoot, $"job{jobNumber}-{Guid.NewGuid():N}");

        Left = OffscreenX;
        Top = OffscreenY;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) => PlaceOffscreen();

        // Alt+F4 on the shown window must not kill the job; it just sends the window back out of sight.
        Closing += (_, e) =>
        {
            if (_shuttingDown)
                return;

            e.Cancel = true;
            SetPeek(false);
        };
    }

    private bool _shuttingDown;

    public static string JobsRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenRecorderApp", "jobs");

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>Process id of this window's own browser process; per-app audio capture is pointed at it.</summary>
    public int BrowserProcessId => _browserPid;

    public string PageTitle => WebView.CoreWebView2?.DocumentTitle ?? "";

    /// <summary>Set if the browser or the page crashed, so the job can fail with a reason instead of recording a frozen frame.</summary>
    public string? FailureReason { get; private set; }

    /// <summary>Video and stream addresses the page loaded (like a download manager's detector); only filled when asked for.</summary>
    public List<string> MediaSeen { get; } = new();

    public async Task StartAsync(Uri uri, IReadOnlyList<CookieSnapshot>? cookies, CancellationToken ct, bool sniffMedia = false)
    {
        WebView.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = _profileFolder,
            AdditionalBrowserArguments = BrowserArguments
        };

        await WebView.EnsureCoreWebView2Async();
        var core = WebView.CoreWebView2;
        _browserPid = (int)core.BrowserProcessId;

        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;

        // Nobody is here to answer prompts, so nothing may wait on one.
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.ScriptDialogOpening += (_, e) => e.Accept();
        core.NewWindowRequested += (_, e) =>
        {
            // A pop-up would be a real window on the user's desktop, outside the recording. Keep it in this tab.
            e.Handled = true;
            if (!string.IsNullOrEmpty(e.Uri))
                core.Navigate(e.Uri);
        };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessExited)
                FailureReason = $"The page's browser crashed ({e.ProcessFailedKind}).";
        };
        core.FrameCreated += (_, e) => TrackFrame(e.Frame);

        if (sniffMedia)
        {
            core.WebResourceResponseReceived += (_, e) =>
            {
                try
                {
                    string type = e.Response.Headers.Contains("Content-Type") ? e.Response.Headers.GetHeader("Content-Type") : "";
                    string url = e.Request.Uri;
                    string path = url.Split('?')[0];
                    bool media = type.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                        || type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase)
                        || type.Contains("dash+xml", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)
                        || path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
                    if (media && MediaSeen.Count < 30 && !MediaSeen.Contains(path))
                        MediaSeen.Add(path);
                }
                catch (Exception)
                {
                    // a response without readable headers is simply not interesting
                }
            };
        }

        if (cookies is { Count: > 0 })
        {
            foreach (var c in cookies)
            {
                var cookie = core.CookieManager.CreateCookie(c.Name, c.Value, c.Domain, c.Path);
                if (!c.IsSession)
                    cookie.Expires = c.Expires;
                cookie.IsHttpOnly = c.IsHttpOnly;
                cookie.IsSecure = c.IsSecure;
                cookie.SameSite = c.SameSite;
                core.CookieManager.AddOrUpdateCookie(cookie);
            }
        }

        await NavigateAsync(core, uri, ct);
    }

    private void TrackFrame(CoreWebView2Frame frame)
    {
        _frames.Add(frame);
        frame.Destroyed += (_, _) => _frames.Remove(frame);
        frame.FrameCreated += (_, e) => TrackFrame(e.Frame);
    }

    private static async Task NavigateAsync(CoreWebView2 core, Uri uri, CancellationToken ct)
    {
        var done = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e);

        core.NavigationCompleted += OnCompleted;
        try
        {
            core.Navigate(uri.ToString());
            var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(60), ct));
            ct.ThrowIfCancellationRequested();

            if (finished != done.Task)
                throw new TimeoutException("The page took more than a minute to load.");

            var result = done.Task.Result;
            if (!result.IsSuccess)
                throw new InvalidOperationException($"The page could not be loaded ({result.WebErrorStatus}).");
        }
        finally
        {
            core.NavigationCompleted -= OnCompleted;
        }
    }

    /// <summary>
    /// Looks for the page's main video (also inside embedded players) and, when <paramref name="play"/> is set, starts it.
    /// </summary>
    public async Task<PlaybackProbe> ProbeAsync(PlaybackAction action)
    {
        var core = WebView.CoreWebView2;
        if (core is null)
            return PlaybackProbe.None;

        string script = ProbeScript.Replace("__ACTION__", action.ToString().ToLowerInvariant());
        var results = new List<PlaybackProbe>();

        async Task Run(Func<Task<string>> execute)
        {
            try
            {
                var parsed = Parse(await execute());
                if (parsed.Found)
                    results.Add(parsed);
            }
            catch (Exception)
            {
                // a frame that navigated away or was destroyed mid-call: just skip it this round
            }
        }

        await Run(() => core.ExecuteScriptAsync(script));
        foreach (var frame in _frames.ToArray())
            await Run(() => frame.ExecuteScriptAsync(script));

        // Embedded course players live in frames; prefer whichever video is actually moving.
        return results.OrderByDescending(r => r.Playing).FirstOrDefault() ?? PlaybackProbe.None;
    }

    /// <summary>Scrolls to the bottom until the page stops growing, so lazily loaded lists are complete.</summary>
    public async Task ScrollThroughPageAsync(CancellationToken ct)
    {
        var core = WebView.CoreWebView2;
        double last = -1;
        for (int i = 0; i < 12; i++)
        {
            ct.ThrowIfCancellationRequested();
            string result = await core.ExecuteScriptAsync(
                "(() => { window.scrollTo(0, document.documentElement.scrollHeight); return document.documentElement.scrollHeight; })()");
            await Task.Delay(700, ct);
            if (double.TryParse(result, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h))
            {
                if (h == last)
                    break;
                last = h;
            }
        }

        await core.ExecuteScriptAsync("window.scrollTo(0, 0)");
    }

    /// <summary>Every link on the page (and inside embedded frames) with the text a person would see for it.</summary>
    public async Task<List<(string Href, string Text)>> CollectLinksAsync()
    {
        const string script = """
            (() => Array.from(document.querySelectorAll('a[href]')).map(a => ({
              href: a.href,
              text: (a.innerText || a.title || a.getAttribute('aria-label') || (a.querySelector('img') && a.querySelector('img').alt) || '')
                      .replace(/\s+/g, ' ').trim().slice(0, 140)
            })))()
            """;

        var found = new List<(string, string)>();
        var core = WebView.CoreWebView2;

        async Task Run(Func<Task<string>> execute)
        {
            try
            {
                using var doc = JsonDocument.Parse(await execute());
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return;
                foreach (var item in doc.RootElement.EnumerateArray())
                    found.Add((item.GetProperty("href").GetString() ?? "", item.GetProperty("text").GetString() ?? ""));
            }
            catch (Exception)
            {
                // a frame that went away mid-call
            }
        }

        await Run(() => core.ExecuteScriptAsync(script));
        foreach (var frame in _frames.ToArray())
            await Run(() => frame.ExecuteScriptAsync(script));
        return found;
    }

    private static PlaybackProbe Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("found", out var found) || !found.GetBoolean())
            return PlaybackProbe.None;

        return new PlaybackProbe(
            true,
            root.GetProperty("playing").GetBoolean(),
            root.GetProperty("ended").GetBoolean(),
            root.GetProperty("t").GetDouble(),
            root.GetProperty("dur").GetDouble(),
            root.GetProperty("ad").GetBoolean());
    }

    /// <summary>Starts the page's video and waits until it is really playing.</summary>
    public async Task<PlaybackProbe> WaitForPlaybackAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        PlaybackProbe last = PlaybackProbe.None;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (FailureReason is not null)
                throw new InvalidOperationException(FailureReason);

            last = await ProbeAsync(PlaybackAction.Play);
            if (last is { Playing: true, Time: > 0 })
                return last;

            await Task.Delay(1000, ct);
        }

        throw new TimeoutException(last.Found
            ? "A video was found but it would not start playing."
            : "No video started on this page. It may need you to sign in, accept cookies or press Play first.");
    }

    /// <summary>
    /// Brings the hidden browser onto the screen (or sends it back) so you can see what a job is doing, accept a
    /// cookie banner, press Play or sign in yourself. Recording carries on either way.
    /// </summary>
    public void SetPeek(bool on)
    {
        var hwnd = Handle;
        long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();

        if (on)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style & ~(WsExToolWindow | WsExNoActivate)));
            int x = Math.Max(0, (GetSystemMetrics(0) - Width1) / 2);
            int y = Math.Max(0, (GetSystemMetrics(1) - Height1) / 2);
            SetWindowPos(hwnd, IntPtr.Zero, x, y, Width1, Height1, SwpNoZOrder | SwpFrameChanged);
            Activate();
        }
        else
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style | WsExToolWindow | WsExNoActivate));
            SetWindowPos(hwnd, IntPtr.Zero, OffscreenX, OffscreenY, Width1, Height1, SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }

        IsPeeking = on;
    }

    public bool IsPeeking { get; private set; }

    /// <summary>Closes the window and its browser, then removes the throw-away profile once the browser has let go of it.</summary>
    public void Shutdown()
    {
        _shuttingDown = true;
        int pid = _browserPid;
        string folder = _profileFolder;

        try
        {
            WebView.Dispose();
        }
        catch (Exception)
        {
            // already torn down
        }

        Close();

        _ = Task.Run(() =>
        {
            if (pid > 0)
            {
                try
                {
                    using var browser = Process.GetProcessById(pid);
                    browser.WaitForExit(15000);
                }
                catch (Exception)
                {
                    // already gone
                }
            }

            DeleteFolder(folder);
        });
    }

    /// <summary>Removes leftovers from runs that crashed. Folders still in use are skipped.</summary>
    public static void SweepStaleProfiles()
    {
        try
        {
            if (!Directory.Exists(JobsRoot))
                return;

            foreach (var dir in Directory.GetDirectories(JobsRoot))
                DeleteFolder(dir, attempts: 1);
        }
        catch (Exception)
        {
            // best effort
        }
    }

    private static void DeleteFolder(string folder, int attempts = 6)
    {
        for (int i = 0; i < attempts; i++)
        {
            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception)
            {
                Thread.Sleep(1000); // helper processes can outlive the main one by a moment
            }
        }
    }

    private void PlaceOffscreen()
    {
        var hwnd = Handle;
        long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style | WsExToolWindow | WsExNoActivate));
        SetWindowPos(hwnd, IntPtr.Zero, OffscreenX, OffscreenY, Width1, Height1,
            SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
    private const uint SwpNoZOrder = 0x4, SwpNoActivate = 0x10, SwpFrameChanged = 0x20;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
