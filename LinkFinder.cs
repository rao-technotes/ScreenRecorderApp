namespace ScreenRecorderApp;

/// <summary>A link found on a page, with the text shown for it and a guess at whether it leads to a video.</summary>
public sealed record FoundLink(Uri Url, string Text, bool LooksLikeVideo);

public sealed record LinkSearchResult(string PageTitle, bool PageHasVideo, IReadOnlyList<string> MediaSeen, IReadOnlyList<FoundLink> Links);

/// <summary>
/// Reads a page the way a download manager does: loads it in a hidden browser, watches for video traffic, and collects its
/// links so a whole list of lessons can be queued at once. It only reads; it never clicks anything.
/// </summary>
public static class LinkFinder
{
    private static readonly string[] VideoHosts =
        { "youtube.com", "youtu.be", "vimeo.com", "dailymotion.com", "twitch.tv", "wistia.com", "loom.com", "ted.com", "bilibili.com" };

    private static readonly string[] VideoExtensions = { ".mp4", ".webm", ".mov", ".mkv", ".m3u8", ".mpd" };

    private static readonly string[] VideoWords =
        { "watch", "video", "videos", "lecture", "lectures", "lesson", "lessons", "class", "tutorial", "episode", "player", "embed", "course", "module", "session" };

    private static readonly string[] NotWebPages =
        { ".jpg", ".jpeg", ".png", ".gif", ".svg", ".webp", ".css", ".js", ".ico", ".pdf", ".zip", ".rar", ".7z", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".exe", ".msi" };

    public static async Task<LinkSearchResult> FindAsync(Uri page, IReadOnlyList<CookieSnapshot>? cookies, CancellationToken ct)
    {
        var window = new JobBrowserWindow(0);
        window.Show();
        try
        {
            await window.StartAsync(page, cookies, ct, sniffMedia: true);
            await Task.Delay(1500, ct); // let scripts build their lists
            await window.ScrollThroughPageAsync(ct);

            string title = window.PageTitle;
            bool hasVideo = (await window.ProbeAsync(PlaybackAction.Look)).Found || window.MediaSeen.Count > 0;
            var raw = await window.CollectLinksAsync();

            var seen = new HashSet<string> { Normalize(page) };
            var links = new List<FoundLink>();
            foreach (var (href, text) in raw)
            {
                if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    continue;
                if (NotWebPages.Any(e => uri.AbsolutePath.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!seen.Add(Normalize(uri)))
                    continue;

                links.Add(new FoundLink(uri, text, LooksLikeVideo(uri)));
            }

            // Likely videos first; each group keeps the order of the page, which is the order of the lessons.
            var ordered = links.Where(l => l.LooksLikeVideo).Concat(links.Where(l => !l.LooksLikeVideo)).ToList();
            return new LinkSearchResult(title, hasVideo, window.MediaSeen.ToList(), ordered);
        }
        finally
        {
            window.Shutdown();
        }
    }

    private static string Normalize(Uri uri) => uri.GetLeftPart(UriPartial.Query).TrimEnd('/');

    private static bool LooksLikeVideo(Uri uri)
    {
        string host = uri.Host.ToLowerInvariant();
        if (VideoHosts.Any(h => host == h || host.EndsWith("." + h)))
            return true;

        string path = uri.AbsolutePath.ToLowerInvariant();
        if (VideoExtensions.Any(path.EndsWith))
            return true;

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(s => VideoWords.Any(w => s == w || s.StartsWith(w + "-") || s.StartsWith(w + "_")));
    }
}
