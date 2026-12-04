using System.Net;
using System.Text.RegularExpressions;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public enum GrabberFilterPreset
{
    All,
    Video,
    Audio,
    Images,
    Archives,
    Documents,
    Programs,
    CustomExtensions
}

public sealed class GrabbedLinkItem
{
    public bool IsSelected { get; set; } = true;
    public string Url { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public DownloadCategory Category { get; set; }
    public string Extension { get; set; } = string.Empty;
    public long SizeBytes { get; set; } = -1;
    public string SourceTag { get; set; } = "link";
    public string SizeText => SizeBytes >= 0 ? CategoryClassifier.FormatBytes(SizeBytes) : "--";
}

public sealed partial class SiteGrabberService
{
    private static readonly Dictionary<GrabberFilterPreset, HashSet<string>> PresetExtensions = new()
    {
        [GrabberFilterPreset.Video] = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".webm", ".avi", ".mov", ".flv", ".wmv", ".m3u8", ".ts" },
        [GrabberFilterPreset.Audio] = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".opus" },
        [GrabberFilterPreset.Images] = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".svg" },
        [GrabberFilterPreset.Archives] = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar", ".7z", ".tar", ".gz", ".xz", ".iso" },
        [GrabberFilterPreset.Documents] = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".epub", ".csv" },
        [GrabberFilterPreset.Programs] = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".apk", ".dmg", ".deb", ".rpm" }
    };

    public async Task<List<GrabbedLinkItem>> GrabAsync(
        string startUrl,
        AppSettings settings,
        GrabberFilterPreset preset = GrabberFilterPreset.All,
        string? customExtensionsCsv = null,
        int maxDepth = 0,
        bool sameDomainOnly = true,
        bool probeSizes = false,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(startUrl, UriKind.Absolute, out var rootUri) ||
            (rootUri.Scheme != Uri.UriSchemeHttp && rootUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Geçerli bir HTTP/HTTPS adresi girin.", nameof(startUrl));
        }

        maxDepth = Math.Clamp(maxDepth, 0, 2);
        var customExts = ParseCustomExtensions(customExtensionsCsv);

        using var client = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(20));
        var visitedPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var discoveredLinks = new Dictionary<string, GrabbedLinkItem>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(Uri PageUri, int Depth)>();
        queue.Enqueue((rootUri, 0));

        while (queue.Count > 0 && !ct.IsCancellationRequested)
        {
            var (pageUri, depth) = queue.Dequeue();
            if (!visitedPages.Add(pageUri.ToString()) || visitedPages.Count > 25)
                continue;

            progress?.Report($"Taranıyor ({visitedPages.Count}): {pageUri}");

            string html;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, pageUri);
                req.Headers.TryAddWithoutValidation("User-Agent", settings.CustomUserAgent);
                using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    continue;

                var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                    !mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase) &&
                    !mediaType.Contains("text", StringComparison.OrdinalIgnoreCase))
                {
                    // Direct downloadable file URL itself
                    AddCandidate(pageUri.ToString(), "direct", discoveredLinks, preset, customExts);
                    continue;
                }

                html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch when (!ct.IsCancellationRequested)
            {
                continue;
            }

            var extracted = ExtractUrlsFromHtml(html, pageUri);
            foreach (var (url, tag) in extracted)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var targetUri))
                    continue;
                if (sameDomainOnly && !targetUri.Host.Equals(rootUri.Host, StringComparison.OrdinalIgnoreCase))
                    continue;

                AddCandidate(targetUri.ToString(), tag, discoveredLinks, preset, customExts);

                if (depth < maxDepth &&
                    tag == "a" &&
                    LooksLikeHtmlPage(targetUri) &&
                    targetUri.Host.Equals(rootUri.Host, StringComparison.OrdinalIgnoreCase))
                {
                    queue.Enqueue((targetUri, depth + 1));
                }
            }
        }

        var items = discoveredLinks.Values.ToList();

        if (probeSizes && items.Count > 0)
        {
            progress?.Report($"Dosya boyutları sorgulanıyor ({items.Count} bağlantı)...");
            using var sem = new SemaphoreSlim(8);
            var tasks = items.Take(100).Select(async item =>
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Head, item.Url);
                    req.Headers.TryAddWithoutValidation("User-Agent", settings.CustomUserAgent);
                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentLength is long len)
                        item.SizeBytes = len;
                }
                catch { }
                finally { sem.Release(); }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        return items;
    }

    public static List<(string Url, string Tag)> ExtractUrlsFromHtml(string html, Uri baseUri)
    {
        var results = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string raw, string tag)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            raw = WebUtility.HtmlDecode(raw.Trim());
            if (raw.StartsWith('#') ||
                raw.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return;

            if (Uri.TryCreate(baseUri, raw, out var resolved) &&
                (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps))
            {
                var clean = resolved.GetLeftPart(UriPartial.Query);
                if (seen.Add(clean))
                    results.Add((clean, tag));
            }
        }

        foreach (Match m in AttrUrlRegex().Matches(html))
        {
            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            var val = m.Groups["val"].Value;
            TryAdd(val, tag);
        }

        foreach (Match m in SrcSetRegex().Matches(html))
        {
            var parts = m.Groups["val"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var p in parts)
            {
                var urlPart = p.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrEmpty(urlPart))
                    TryAdd(urlPart, "img");
            }
        }

        // Also catch raw media URLs inside JSON/scripts
        foreach (Match m in RawMediaUrlRegex().Matches(html))
            TryAdd(m.Value, "media");

        return results;
    }

    public static List<GrabbedLinkItem> FilterLinks(
        IEnumerable<string> rawUrls,
        GrabberFilterPreset preset,
        string? customExtensionsCsv = null)
    {
        var customExts = ParseCustomExtensions(customExtensionsCsv);
        var dict = new Dictionary<string, GrabbedLinkItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in rawUrls)
            AddCandidate(u, "browser", dict, preset, customExts);
        return dict.Values.ToList();
    }

    private static void AddCandidate(
        string url,
        string tag,
        Dictionary<string, GrabbedLinkItem> dict,
        GrabberFilterPreset preset,
        HashSet<string> customExts)
    {
        if (dict.ContainsKey(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return;

        var seg = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        try { seg = Uri.UnescapeDataString(seg); } catch { }
        var ext = Path.GetExtension(seg);

        if (!MatchesPreset(ext, tag, preset, customExts))
            return;

        var fileName = string.IsNullOrWhiteSpace(seg) ? "index.html" : CategoryClassifier.SanitizeFileName(seg);
        dict[url] = new GrabbedLinkItem
        {
            Url = url,
            FileName = fileName,
            Extension = ext.ToLowerInvariant(),
            Category = CategoryClassifier.Classify(fileName),
            SourceTag = tag,
            IsSelected = !string.IsNullOrEmpty(ext) || tag is "video" or "audio" or "source" or "media"
        };
    }

    private static bool MatchesPreset(string ext, string tag, GrabberFilterPreset preset, HashSet<string> customExts)
    {
        if (preset == GrabberFilterPreset.All)
            return true;

        if (preset == GrabberFilterPreset.CustomExtensions)
            return !string.IsNullOrEmpty(ext) && customExts.Contains(ext);

        if (preset == GrabberFilterPreset.Video && tag is "video" or "source" or "media" && string.IsNullOrEmpty(ext))
            return true;
        if (preset == GrabberFilterPreset.Audio && tag is "audio" && string.IsNullOrEmpty(ext))
            return true;

        return !string.IsNullOrEmpty(ext) &&
               PresetExtensions.TryGetValue(preset, out var set) &&
               set.Contains(ext);
    }

    private static bool LooksLikeHtmlPage(Uri uri)
    {
        var ext = Path.GetExtension(uri.AbsolutePath);
        return string.IsNullOrEmpty(ext) || ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".php", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".asp", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".aspx", StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<string> ParseCustomExtensions(string? csv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(csv)) return set;
        foreach (var raw in csv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var e = raw.TrimStart('*');
            if (!e.StartsWith('.')) e = "." + e;
            set.Add(e);
        }
        return set;
    }

    [GeneratedRegex(@"<(?<tag>a|img|video|audio|source|embed)\b[^>]*?\b(?:href|src|poster)\s*=\s*[""'](?<val>[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex AttrUrlRegex();

    [GeneratedRegex(@"\bsrcset\s*=\s*[""'](?<val>[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex SrcSetRegex();

    [GeneratedRegex(@"https?://[^\s""'<>\\]+\.(?:mp4|mkv|webm|m3u8|mp3|flac|zip|rar|7z|pdf|exe|iso)(?:\?[^\s""'<>\\]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex RawMediaUrlRegex();
}
