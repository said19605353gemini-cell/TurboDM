using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public sealed partial class UrlProbeService
{
    private readonly VideoSiteService _videoService = new();

    public async Task<UrlProbeResult> ProbeAsync(
        string url,
        AppSettings settings,
        DownloadItem? headerTemplate = null,
        CancellationToken ct = default)
    {
        var result = new UrlProbeResult { RequestedUrl = url, FinalUrl = url };
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            result.ErrorMessage = "Geçersiz HTTP/HTTPS bağlantısı.";
            return result;
        }

        if (headerTemplate?.IsVideoPage == true || VideoSiteService.IsKnownVideoSiteUrl(url))
        {
            return await _videoService.ProbeVideoPageAsync(url, settings, headerTemplate, ct).ConfigureAwait(false);
        }

        try
        {
            DiagnosticLogger.LogItem(headerTemplate, "Probe", $"HTTP bağlantı kontrol ediliyor: {url}");
            using var client = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(Math.Clamp(settings.ConnectTimeoutSeconds, 5, 60)));
            var template = headerTemplate ?? new DownloadItem { Url = url };

            // First try HEAD
            HttpResponseMessage? headResp = null;
            try
            {
                using var headReq = new HttpRequestMessage(HttpMethod.Head, uri);
                HttpClientFactory.ApplyItemHeaders(headReq, template, settings);
                headResp = await client.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                DiagnosticLogger.LogItem(headerTemplate, "Probe", $"HEAD yanıtı: HTTP {(int)headResp.StatusCode} ({headResp.ReasonPhrase})");
            }
            catch (Exception headEx) when (!ct.IsCancellationRequested)
            {
                DiagnosticLogger.LogItem(headerTemplate, "Probe", $"HEAD başarısız ({headEx.GetType().Name}: {headEx.Message}), GET Range 0-0 denenecek.");
            }

            if (headResp is not null && headResp.IsSuccessStatusCode)
            {
                PopulateFromResponse(headResp, result);
                headResp.Dispose();

                // Even if HEAD returned 200, check if server actually supports Range via 0-0 probe when unclear
                if (!result.IsResumable && result.TotalBytes > 0)
                    await TryRangeZeroProbeAsync(client, result, template, settings, ct).ConfigureAwait(false);
            }
            else
            {
                headResp?.Dispose();
                await TryRangeZeroProbeAsync(client, result, template, settings, ct).ConfigureAwait(false);
            }

            // Detect HLS playlist
            if (IsM3u8(result.FinalUrl, result.ContentType))
            {
                result.IsHlsPlaylist = true;
                result.FileName = EnsureExtension(result.FileName, ".ts");
                await TryParseHlsMasterAsync(client, result, template, settings, ct).ConfigureAwait(false);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogException("Probe", ex, headerTemplate, "HTTP Probe hatası");
            result.ErrorMessage = ex.Message;
            return result;
        }
    }

    private static async Task TryRangeZeroProbeAsync(
        HttpClient client,
        UrlProbeResult result,
        DownloadItem template,
        AppSettings settings,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, result.FinalUrl);
        HttpClientFactory.ApplyItemHeaders(req, template, settings);
        req.Headers.Range = new RangeHeaderValue(0, 0);

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        result.HttpStatusCode = (int)resp.StatusCode;
        DiagnosticLogger.LogItem(template, "Probe",
            $"GET Range 0-0 yanıtı: HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}) | ContentRange={resp.Content.Headers.ContentRange?.ToString() ?? "-"} | ContentLen={resp.Content.Headers.ContentLength?.ToString() ?? "-"}");

        if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.PartialContent)
        {
            result.ErrorMessage = $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})";
            return;
        }

        PopulateFromResponse(resp, result);

        if (resp.StatusCode == HttpStatusCode.PartialContent)
        {
            result.IsResumable = true;
            if (resp.Content.Headers.ContentRange?.Length is long totalLen)
                result.TotalBytes = totalLen;
        }
    }

    private static void PopulateFromResponse(HttpResponseMessage resp, UrlProbeResult result)
    {
        result.Success = true;
        result.HttpStatusCode = (int)resp.StatusCode;
        result.FinalUrl = resp.RequestMessage?.RequestUri?.ToString() ?? result.FinalUrl;
        result.ContentType = resp.Content.Headers.ContentType?.MediaType;
        result.ETag = resp.Headers.ETag?.Tag;
        result.LastModified = resp.Content.Headers.LastModified?.ToString("O");

        if (resp.Content.Headers.ContentLength is long len && result.TotalBytes < 0 && resp.StatusCode != HttpStatusCode.PartialContent)
            result.TotalBytes = len;

        if (resp.Content.Headers.ContentRange?.Length is long rangeLen)
            result.TotalBytes = rangeLen;

        if (resp.Headers.AcceptRanges.Any(v => v.Equals("bytes", StringComparison.OrdinalIgnoreCase)) ||
            resp.StatusCode == HttpStatusCode.PartialContent)
        {
            result.IsResumable = true;
        }

        result.FileName = ResolveFileName(resp, result.FinalUrl, result.ContentType);
    }

    private static string ResolveFileName(HttpResponseMessage resp, string finalUrl, string? contentType)
    {
        // 1. Try Content-Disposition filename* or filename
        var cd = resp.Content.Headers.ContentDisposition;
        var rawName = cd?.FileNameStar ?? cd?.FileName;
        if (!string.IsNullOrWhiteSpace(rawName))
        {
            rawName = rawName.Trim('"', '\'', ' ');
            try { rawName = Uri.UnescapeDataString(rawName); } catch { }
            return CategoryClassifier.SanitizeFileName(rawName);
        }

        if (resp.Content.Headers.TryGetValues("Content-Disposition", out var cdValues))
        {
            var joined = string.Join(";", cdValues);
            var mStar = FilenameStarRegex().Match(joined);
            if (mStar.Success)
                return CategoryClassifier.SanitizeFileName(Uri.UnescapeDataString(mStar.Groups[1].Value));

            var mPlain = FilenamePlainRegex().Match(joined);
            if (mPlain.Success)
                return CategoryClassifier.SanitizeFileName(mPlain.Groups[1].Value.Trim('"', '\''));
        }

        // 2. Try URL path segment
        if (Uri.TryCreate(finalUrl, UriKind.Absolute, out var uri))
        {
            var seg = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (!string.IsNullOrWhiteSpace(seg))
            {
                try { seg = Uri.UnescapeDataString(seg); } catch { }
                seg = CategoryClassifier.SanitizeFileName(seg);
                if (!Path.HasExtension(seg))
                {
                    var ext = CategoryClassifier.GetExtensionForMime(contentType);
                    if (!string.IsNullOrEmpty(ext))
                        seg += ext;
                }
                return seg;
            }
        }

        var fallbackExt = CategoryClassifier.GetExtensionForMime(contentType) ?? ".bin";
        return $"download_{DateTime.Now:yyyyMMdd_HHmmss}{fallbackExt}";
    }

    private static bool IsM3u8(string url, string? contentType)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) &&
            u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            return true;

        return contentType is not null &&
               (contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase));
    }

    private static string EnsureExtension(string fileName, string targetExt)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = "stream";
        var currentExt = Path.GetExtension(fileName);
        if (currentExt.Equals(".m3u8", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(currentExt))
            return baseName + targetExt;
        return fileName;
    }

    private static async Task TryParseHlsMasterAsync(
        HttpClient client,
        UrlProbeResult result,
        DownloadItem template,
        AppSettings settings,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, result.FinalUrl);
            HttpClientFactory.ApplyItemHeaders(req, template, settings);
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;

            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var baseUri = new Uri(result.FinalUrl);

            for (int i = 0; i < lines.Length - 1; i++)
            {
                if (!lines[i].StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
                    continue;

                var attrs = lines[i]["#EXT-X-STREAM-INF:".Length..];
                var nextLine = lines[i + 1];
                if (nextLine.StartsWith('#'))
                    continue;

                long bw = 0;
                var bwMatch = BandwidthRegex().Match(attrs);
                if (bwMatch.Success)
                    long.TryParse(bwMatch.Groups[1].Value, out bw);

                string? res = null;
                var resMatch = ResolutionRegex().Match(attrs);
                if (resMatch.Success)
                    res = resMatch.Groups[1].Value;

                var variantUri = new Uri(baseUri, nextLine).ToString();
                result.HlsVariants.Add(new HlsVariantInfo
                {
                    Url = variantUri,
                    Bandwidth = bw,
                    Resolution = res
                });
            }

            result.HlsVariants = result.HlsVariants
                .OrderByDescending(v => v.Bandwidth)
                .ToList();
        }
        catch
        {
            // Keep probe successful even if variant preview parse fails
        }
    }

    [GeneratedRegex(@"filename\*=UTF-8''([^;\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex FilenameStarRegex();

    [GeneratedRegex(@"filename=([^;\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex FilenamePlainRegex();

    [GeneratedRegex(@"BANDWIDTH=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex BandwidthRegex();

    [GeneratedRegex(@"RESOLUTION=(\d+x\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ResolutionRegex();
}
