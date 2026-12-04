using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public sealed partial class VideoSiteService
{
    public const string YtDlpReleaseUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    public const string FfmpegEssentialsZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    public static string ToolsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TurboDM", "Tools");

    public static bool IsKnownVideoSiteUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host.StartsWith("m.")) host = host[2..];

        return host is "youtube.com" or "youtu.be" or "music.youtube.com" or
               "vimeo.com" or "player.vimeo.com" or
               "dailymotion.com" or "dai.ly" or
               "tiktok.com" or
               "instagram.com" or
               "twitter.com" or "x.com" or
               "twitch.tv" or "clips.twitch.tv" or
               "kick.com" or
               "facebook.com" or "fb.watch" or
               "reddit.com" or "v.redd.it" or
               "soundcloud.com" or
               "vk.com" or "bilibili.com" or
               "rumble.com" or "odysee.com" or "streamable.com";
    }

    public static string? FindYtDlpExecutable(AppSettings settings) =>
        ResolveExecutable(settings.CustomYtDlpPath, "yt-dlp.exe", "yt-dlp");

    public static string? FindFfmpegExecutable(AppSettings settings) =>
        ResolveExecutable(settings.CustomFfmpegPath, "ffmpeg.exe", "ffmpeg");

    private static string? ResolveExecutable(string? customPath, string exeName, string unixName)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            return customPath;

        var toolPath = Path.Combine(ToolsDirectory, exeName);
        if (File.Exists(toolPath))
            return toolPath;

        var localPath = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(localPath))
            return localPath;

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var p1 = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(p1)) return p1;
                    var p2 = Path.Combine(dir.Trim(), unixName);
                    if (File.Exists(p2)) return p2;
                }
                catch { }
            }
        }

        return null;
    }

    public async Task<string> InstallYtDlpAsync(
        AppSettings settings,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolsDirectory);
        var targetPath = Path.Combine(ToolsDirectory, "yt-dlp.exe");
        var tempPath = targetPath + ".tmp";

        using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(10));
        using var resp = await client.GetAsync(YtDlpReleaseUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        long? total = resp.Content.Headers.ContentLength;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            var buf = new byte[65536];
            long readTotal = 0;
            int read;
            while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                readTotal += read;
                if (total > 0)
                    progress?.Report(Math.Clamp((double)readTotal / total.Value * 100.0, 0, 100));
            }
        }

        File.Move(tempPath, targetPath, overwrite: true);
        return targetPath;
    }

    public async Task<string> InstallFfmpegAsync(
        AppSettings settings,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolsDirectory);
        var zipPath = Path.Combine(ToolsDirectory, "ffmpeg_download.zip.tmp");
        var targetFfmpeg = Path.Combine(ToolsDirectory, "ffmpeg.exe");
        var targetFfprobe = Path.Combine(ToolsDirectory, "ffprobe.exe");

        try
        {
            using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(20));
            using var resp = await client.GetAsync(FfmpegEssentialsZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long? total = resp.Content.Headers.ContentLength;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buf = new byte[65536];
                long readTotal = 0;
                int read;
                while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    readTotal += read;
                    if (total > 0)
                        progress?.Report(Math.Clamp((double)readTotal / total.Value * 95.0, 0, 95));
                }
            }

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        entry.ExtractToFile(targetFfmpeg, overwrite: true);
                    else if (entry.Name.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                        entry.ExtractToFile(targetFfprobe, overwrite: true);
                }
            }

            progress?.Report(100);
            if (!File.Exists(targetFfmpeg))
                throw new FileNotFoundException("İndirilen arşiv içinde ffmpeg.exe bulunamadı.");

            return targetFfmpeg;
        }
        finally
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
        }
    }

    public async Task<UrlProbeResult> ProbeVideoPageAsync(
        string url,
        AppSettings settings,
        DownloadItem? template = null,
        CancellationToken ct = default)
    {
        var result = new UrlProbeResult
        {
            RequestedUrl = url,
            FinalUrl = url,
            IsVideoPage = true,
            IsResumable = true
        };

        var ytDlp = FindYtDlpExecutable(settings);
        if (!string.IsNullOrWhiteSpace(ytDlp))
        {
            var hasFfmpeg = !string.IsNullOrWhiteSpace(FindFfmpegExecutable(settings));
            try
            {
                var json = await RunYtDlpMetadataJsonAsync(ytDlp, url, settings, template, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    ParseYtDlpMetadataJson(json, hasFfmpeg, result);
                    result.Success = true;
                    return result;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        // yt-dlp not available yet: try pure C# HTML fallback for direct embedded videos
        result.VideoToolsMissing = true;
        try
        {
            var fallbackFormats = await ExtractDirectMediaFromHtmlAsync(url, settings, template, ct).ConfigureAwait(false);
            if (fallbackFormats.Count > 0)
            {
                result.VideoFormats.AddRange(fallbackFormats);
                result.FileName = CategoryClassifier.SanitizeFileName((result.VideoTitle ?? "video") + ".mp4");
                result.Success = true;
                return result;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        result.Success = false;
        result.ErrorMessage = "YouTube ve video siteleri için 'yt-dlp' motoru gerekli. Aşağıdan tek tıkla kurabilirsiniz.";
        return result;
    }

    public static void ParseYtDlpMetadataJson(string json, bool hasFfmpeg, UrlProbeResult result)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("entries", out var entries) &&
            entries.ValueKind == JsonValueKind.Array && entries.GetArrayLength() > 0)
        {
            root = entries[0];
        }

        var title = root.TryGetProperty("title", out var tProp) ? tProp.GetString() : null;
        if (string.IsNullOrWhiteSpace(title))
            title = "video";

        result.VideoTitle = title;
        result.FileName = CategoryClassifier.SanitizeFileName(title) + ".mp4";

        var formats = new List<VideoFormatInfo>();
        var rawFormats = new List<(string Id, string Ext, int Height, long Size, bool HasVideo, bool HasAudio, string Url)>();

        if (root.TryGetProperty("formats", out var fmtsProp) && fmtsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fmtsProp.EnumerateArray())
            {
                var id = f.TryGetProperty("format_id", out var idP) ? idP.GetString() ?? "" : "";
                var ext = f.TryGetProperty("ext", out var extP) ? extP.GetString() ?? "mp4" : "mp4";
                int height = f.TryGetProperty("height", out var hP) && hP.ValueKind == JsonValueKind.Number ? hP.GetInt32() : 0;
                long size = -1;
                if (f.TryGetProperty("filesize", out var fsP) && fsP.ValueKind == JsonValueKind.Number)
                    size = fsP.GetInt64();
                else if (f.TryGetProperty("filesize_approx", out var fsaP) && fsaP.ValueKind == JsonValueKind.Number)
                    size = fsaP.GetInt64();

                var vcodec = f.TryGetProperty("vcodec", out var vcP) ? vcP.GetString() : "none";
                var acodec = f.TryGetProperty("acodec", out var acP) ? acP.GetString() : "none";
                var directUrl = f.TryGetProperty("url", out var uP) ? uP.GetString() ?? "" : "";

                bool hasV = !string.IsNullOrWhiteSpace(vcodec) && !vcodec.Equals("none", StringComparison.OrdinalIgnoreCase);
                bool hasA = !string.IsNullOrWhiteSpace(acodec) && !acodec.Equals("none", StringComparison.OrdinalIgnoreCase);

                if (hasV || hasA)
                    rawFormats.Add((id, ext, height, size, hasV, hasA, directUrl));
            }
        }

        long bestAudioSize = rawFormats
            .Where(f => !f.HasVideo && f.HasAudio && f.Size > 0)
            .Select(f => f.Size)
            .DefaultIfEmpty(0)
            .Max();

        // Primary automatic option
        long bestSingleOrMergedSize = rawFormats
            .Where(f => f.HasVideo)
            .Select(f => f.Size > 0 ? f.Size + (f.HasAudio ? 0 : bestAudioSize) : -1)
            .DefaultIfEmpty(-1)
            .Max();

        formats.Add(new VideoFormatInfo
        {
            FormatSelector = hasFfmpeg
                ? "bestvideo[ext=mp4]+bestaudio[ext=m4a]/bestvideo+bestaudio/best[ext=mp4]/best"
                : "best[ext=mp4]/best",
            Extension = "mp4",
            Resolution = "Auto",
            EstimatedBytes = bestSingleOrMergedSize,
            DisplayName = hasFfmpeg
                ? "En İyi Kalite (Otomatik MP4)"
                : "En İyi Tek Dosya (MP4 - FFmpeg olmadan)"
        });

        // Distinct resolutions sorted high to low
        var heights = rawFormats
            .Where(f => f.HasVideo && f.Height >= 144 && (hasFfmpeg || f.HasAudio))
            .GroupBy(f => f.Height)
            .OrderByDescending(g => g.Key);

        foreach (var grp in heights)
        {
            int h = grp.Key;
            var bestForH = grp
                .OrderByDescending(f => f.Ext.Equals("mp4", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.HasAudio)
                .ThenByDescending(f => f.Size)
                .First();

            long est = bestForH.Size > 0
                ? (bestForH.HasAudio ? bestForH.Size : bestForH.Size + bestAudioSize)
                : -1;

            string label = h switch
            {
                >= 2160 => $"{h}p 4K",
                >= 1440 => $"{h}p 2K",
                >= 1080 => $"{h}p Full HD",
                >= 720 => $"{h}p HD",
                _ => $"{h}p"
            };
            string sizeStr = est > 0 ? $" (~{CategoryClassifier.FormatBytes(est)})" : "";

            string selector = hasFfmpeg
                ? $"bestvideo[height<={h}][ext=mp4]+bestaudio[ext=m4a]/bestvideo[height<={h}]+bestaudio/best[height<={h}]"
                : bestForH.Id;

            formats.Add(new VideoFormatInfo
            {
                FormatSelector = selector,
                DirectUrl = bestForH.HasAudio ? bestForH.Url : string.Empty,
                Extension = "mp4",
                Resolution = $"{h}p",
                EstimatedBytes = est,
                DisplayName = $"{label} MP4{sizeStr}"
            });
        }

        // Audio-only options
        string audioSizeStr = bestAudioSize > 0 ? $" (~{CategoryClassifier.FormatBytes(bestAudioSize)})" : "";
        if (hasFfmpeg)
        {
            formats.Add(new VideoFormatInfo
            {
                FormatSelector = "__AUDIO_MP3__",
                Extension = "mp3",
                IsAudioOnly = true,
                EstimatedBytes = bestAudioSize > 0 ? bestAudioSize : -1,
                DisplayName = $"Sadece Ses - MP3{audioSizeStr}"
            });
        }

        formats.Add(new VideoFormatInfo
        {
            FormatSelector = "bestaudio[ext=m4a]/bestaudio",
            Extension = "m4a",
            IsAudioOnly = true,
            EstimatedBytes = bestAudioSize > 0 ? bestAudioSize : -1,
            DisplayName = $"Sadece Ses - M4A{audioSizeStr}"
        });

        result.VideoFormats = formats;
        result.TotalBytes = formats[0].EstimatedBytes;
    }

    private static async Task<string> RunYtDlpMetadataJsonAsync(
        string ytDlpPath,
        string url,
        AppSettings settings,
        DownloadItem? template,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ytDlpPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };

        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--dump-single-json");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--no-check-certificates");

        var ua = !string.IsNullOrWhiteSpace(template?.UserAgent) ? template.UserAgent : settings.CustomUserAgent;
        if (!string.IsNullOrWhiteSpace(ua))
        {
            psi.ArgumentList.Add("--user-agent");
            psi.ArgumentList.Add(ua);
        }

        if (!string.IsNullOrWhiteSpace(template?.Referer))
        {
            psi.ArgumentList.Add("--referer");
            psi.ArgumentList.Add(template.Referer);
        }

        if (!string.IsNullOrWhiteSpace(template?.CookieHeader))
        {
            psi.ArgumentList.Add("--add-header");
            psi.ArgumentList.Add($"Cookie:{template.CookieHeader}");
        }

        psi.ArgumentList.Add(url);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp başlatılamadı.");
        using var reg = ct.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? $"yt-dlp çıkış kodu: {proc.ExitCode}" : stderr.Trim());

        return stdout;
    }

    private static async Task<List<VideoFormatInfo>> ExtractDirectMediaFromHtmlAsync(
        string url,
        AppSettings settings,
        DownloadItem? template,
        CancellationToken ct)
    {
        using var client = HttpClientFactory.Create(settings, TimeSpan.FromSeconds(15));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (template is not null)
            HttpClientFactory.ApplyItemHeaders(req, template, settings);
        else
            req.Headers.TryAddWithoutValidation("User-Agent", settings.CustomUserAgent);

        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return [];
        var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        var found = new List<VideoFormatInfo>();
        var baseUri = new Uri(url);

        foreach (Match m in DirectVideoRegex().Matches(html))
        {
            var raw = WebUtility.HtmlDecode(m.Groups["u"].Value);
            if (Uri.TryCreate(baseUri, raw, out var resolved) &&
                (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps))
            {
                if (!found.Any(f => f.DirectUrl == resolved.ToString()))
                {
                    found.Add(new VideoFormatInfo
                    {
                        FormatSelector = "direct",
                        DirectUrl = resolved.ToString(),
                        Extension = Path.GetExtension(resolved.AbsolutePath).TrimStart('.').ToLowerInvariant() is { Length: > 0 } e ? e : "mp4",
                        DisplayName = $"Doğrudan Akış ({resolved.AbsolutePath.Split('/').LastOrDefault()})"
                    });
                }
            }
        }

        return found;
    }

    [GeneratedRegex(@"(?:property=[""']og:video(?::secure_url)?[""']\s+content=[""'](?<u>[^""']+)[""']|<(?:video|source)\b[^>]*\bsrc=[""'](?<u>https?://[^""']+\.(?:mp4|webm|m3u8)[^""']*)[""'])", RegexOptions.IgnoreCase)]
    private static partial Regex DirectVideoRegex();
}
