using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public sealed partial class VideoSiteService
{
    public static readonly string[] YtDlpDownloadUrls = OperatingSystem.IsWindows()
        ? ["https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe"]
        : ["https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_linux"];

    public static readonly string[] FfmpegDownloadUrls =
    [
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
    ];

    public static string ToolsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TurboDM", "Tools");

    public static bool IsYouTubeUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host.StartsWith("m.")) host = host[2..];

        return host is "youtube.com" or "youtu.be" or "music.youtube.com" or "youtube-nocookie.com";
    }

    public static string? FindJsRuntimeSpec()
    {
        string[] runtimes = OperatingSystem.IsWindows()
            ? ["deno:deno.exe", "node:node.exe", "bun:bun.exe", "quickjs:qjs.exe"]
            : ["deno:deno", "node:node", "bun:bun", "quickjs:qjs"];

        foreach (var entry in runtimes)
        {
            var sep = entry.IndexOf(':');
            var name = entry[..sep];
            var exe = entry[(sep + 1)..];
            var found = ResolveExecutable(null, exe, exe.Replace(".exe", ""), verifyPeHeader: false);
            if (!string.IsNullOrWhiteSpace(found))
                return $"{name}:{found}";
        }

        if (OperatingSystem.IsWindows())
        {
            string[] commonPaths =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".deno", "bin", "deno.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "nodejs", "node.exe")
            ];
            foreach (var p in commonPaths)
            {
                if (File.Exists(p))
                    return (p.EndsWith("deno.exe", StringComparison.OrdinalIgnoreCase) ? "deno:" : "node:") + p;
            }
        }
        else
        {
            string[] commonUnix =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".deno", "bin", "deno"),
                "/usr/local/bin/deno",
                "/usr/bin/node",
                "/usr/local/bin/node",
                "/usr/bin/nodejs"
            ];
            foreach (var p in commonUnix)
            {
                if (File.Exists(p))
                    return (Path.GetFileName(p).StartsWith("deno", StringComparison.OrdinalIgnoreCase) ? "deno:" : "node:") + p;
            }
        }

        return null;
    }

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
        ResolveExecutable(settings.CustomYtDlpPath, "yt-dlp.exe", "yt-dlp", verifyPeHeader: true);

    public static string? FindFfmpegExecutable(AppSettings settings) =>
        ResolveExecutable(settings.CustomFfmpegPath, "ffmpeg.exe", "ffmpeg", verifyPeHeader: true);

    public static string? FindPythonYtDlpDir()
    {
        var dir = Path.Combine(ToolsDirectory, "py_ytdlp");
        return Directory.Exists(Path.Combine(dir, "yt_dlp")) ? dir : null;
    }

    public static string? FindPythonExecutable()
    {
        var candidates = OperatingSystem.IsWindows()
            ? new[] { "py.exe", "python.exe" }
            : new[] { "python3", "python" };
        foreach (var candidate in candidates)
        {
            var found = ResolveExecutable(null, candidate, candidate, verifyPeHeader: false);
            if (found is not null) return found;
        }
        return null;
    }

    private static string? ResolveExecutable(string? customPath, string exeName, string unixName, bool verifyPeHeader)
    {
        bool IsValid(string path)
        {
            if (!File.Exists(path)) return false;
            if (!verifyPeHeader) return true;
            if (OperatingSystem.IsWindows() && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return IsValidWindowsExe(path);
            if (!OperatingSystem.IsWindows())
                return IsValidLinuxBinaryOrScript(path);
            return true;
        }

        string primaryName = OperatingSystem.IsWindows() ? exeName : unixName;
        string secondaryName = OperatingSystem.IsWindows() ? unixName : exeName;

        if (!string.IsNullOrWhiteSpace(customPath) && IsValid(customPath))
            return customPath;

        var toolPath = Path.Combine(ToolsDirectory, primaryName);
        if (IsValid(toolPath))
            return toolPath;

        var bundledToolsPath = Path.Combine(AppContext.BaseDirectory, "Tools", primaryName);
        if (IsValid(bundledToolsPath))
            return bundledToolsPath;

        var localPath = Path.Combine(AppContext.BaseDirectory, primaryName);
        if (IsValid(localPath))
            return localPath;

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var p1 = Path.Combine(dir.Trim(), primaryName);
                    if (IsValid(p1)) return p1;
                    var p2 = Path.Combine(dir.Trim(), secondaryName);
                    if (IsValid(p2)) return p2;
                }
                catch { }
            }
        }

        return null;
    }

    public static bool IsValidLinuxBinaryOrScript(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 64) return false;
            Span<byte> hdr = stackalloc byte[4];
            using var fs = File.OpenRead(path);
            int n = fs.Read(hdr);
            // ELF (\x7fELF) or shebang script (#!)
            return (n >= 4 && hdr[0] == 0x7F && hdr[1] == (byte)'E' && hdr[2] == (byte)'L' && hdr[3] == (byte)'F') ||
                   (n >= 2 && hdr[0] == (byte)'#' && hdr[1] == (byte)'!');
        }
        catch { return false; }
    }

    public static bool IsValidWindowsExe(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 1024) return false;
            Span<byte> hdr = stackalloc byte[2];
            using var fs = File.OpenRead(path);
            return fs.Read(hdr) == 2 && hdr[0] == (byte)'M' && hdr[1] == (byte)'Z';
        }
        catch { return false; }
    }

    public async Task<string> InstallYtDlpAsync(
        AppSettings settings,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolsDirectory);
        var fileName = OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp";
        var targetPath = Path.Combine(ToolsDirectory, fileName);
        var tempPath = targetPath + ".tmp";

        bool IsValidBinary(string p) => OperatingSystem.IsWindows()
            ? IsValidWindowsExe(p)
            : IsValidLinuxBinaryOrScript(p);

        // Remove any previously corrupted/HTML file
        if (File.Exists(targetPath) && !IsValidBinary(targetPath))
            try { File.Delete(targetPath); } catch { }

        Exception? lastEx = null;
        foreach (var url in YtDlpDownloadUrls)
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(10));
                    using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();

                    var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                    if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Sunucu çalıştırılabilir dosya yerine HTML döndürdü ({url}).");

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

                    if (!IsValidBinary(tempPath))
                        throw new InvalidDataException("İndirilen yt-dlp dosyası geçerli bir çalıştırılabilir dosya değil.");

                    File.Move(tempPath, targetPath, overwrite: true);
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(targetPath,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                    return targetPath;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    DiagnosticLogger.LogException("Installer", ex, context: $"yt-dlp indirme hatası ({url}, deneme {attempt}/3)");
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    if (attempt < 3)
                        await Task.Delay(900 * attempt, ct).ConfigureAwait(false);
                }
            }
        }

        // Fallback: install yt-dlp via Python pip (uses PyPI / Fastly instead of githubusercontent)
        var py = FindPythonExecutable();
        if (!string.IsNullOrWhiteSpace(py))
        {
            try
            {
                var pyTarget = Path.Combine(ToolsDirectory, "py_ytdlp");
                Directory.CreateDirectory(pyTarget);
                var psi = new ProcessStartInfo
                {
                    FileName = py,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                if (Path.GetFileName(py).Equals("py.exe", StringComparison.OrdinalIgnoreCase))
                    psi.ArgumentList.Add("-3");
                psi.ArgumentList.Add("-m");
                psi.ArgumentList.Add("pip");
                psi.ArgumentList.Add("install");
                psi.ArgumentList.Add("--upgrade");
                psi.ArgumentList.Add("--target");
                psi.ArgumentList.Add(pyTarget);
                psi.ArgumentList.Add("yt-dlp");

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                    if (proc.ExitCode == 0 && FindPythonYtDlpDir() is not null)
                    {
                        progress?.Report(100);
                        return pyTarget;
                    }
                }
            }
            catch (Exception pipEx)
            {
                lastEx = new AggregateException(lastEx ?? pipEx, pipEx);
            }
        }

        throw lastEx ?? new InvalidOperationException("yt-dlp indirilemedi.");
    }

    public async Task<string> InstallFfmpegAsync(
        AppSettings settings,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Linux/Debian üzerinde FFmpeg kurmak için terminalden 'sudo apt install ffmpeg' komutunu çalıştırın.");

        Directory.CreateDirectory(ToolsDirectory);
        // Clean up any abandoned zero-byte temp archives from previous interrupted installs
        foreach (var stale in Directory.GetFiles(ToolsDirectory, "ffmpeg*.zip.tmp"))
        {
            try { File.Delete(stale); } catch { }
        }

        var zipPath = Path.Combine(ToolsDirectory, $"ffmpeg_{Guid.NewGuid():N}.zip.tmp");
        var targetFfmpeg = Path.Combine(ToolsDirectory, "ffmpeg.exe");
        var targetFfprobe = Path.Combine(ToolsDirectory, "ffprobe.exe");

        try
        {
            Exception? lastEx = null;
            bool downloaded = false;

            foreach (var url in FfmpegDownloadUrls)
            {
                for (int attempt = 1; attempt <= 2 && !downloaded; attempt++)
                {
                    try
                    {
                        DiagnosticLogger.Log("Installer", $"FFmpeg indiriliyor: {url} (deneme {attempt}/2)");
                        using var client = HttpClientFactory.Create(settings, TimeSpan.FromMinutes(20));
                        using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();

                        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                        DiagnosticLogger.Log("Installer", $"FFmpeg HTTP {(int)resp.StatusCode} | ContentType={mediaType} | Len={resp.Content.Headers.ContentLength?.ToString() ?? "?"}");
                        if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Sunucu zip yerine HTML döndürdü ({url}).");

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
                        downloaded = true;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastEx = ex;
                        DiagnosticLogger.LogException("Installer", ex, context: $"FFmpeg indirme hatası ({url}, deneme {attempt}/2)");
                        try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                        if (attempt < 2)
                            await Task.Delay(800, ct).ConfigureAwait(false);
                    }
                }
                if (downloaded) break;
            }

            if (!downloaded)
                throw lastEx ?? new InvalidOperationException("FFmpeg indirilemedi.");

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

    public static ProcessStartInfo? CreateYtDlpProcessStartInfo(AppSettings settings)
    {
        var ytDlpExe = FindYtDlpExecutable(settings);
        if (!string.IsNullOrWhiteSpace(ytDlpExe))
        {
            return new ProcessStartInfo
            {
                FileName = ytDlpExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
        }

        var pyDir = FindPythonYtDlpDir();
        var pyExe = FindPythonExecutable();
        if (!string.IsNullOrWhiteSpace(pyDir) && !string.IsNullOrWhiteSpace(pyExe))
        {
            var psi = new ProcessStartInfo
            {
                FileName = pyExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            if (Path.GetFileName(pyExe).Equals("py.exe", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add("-3");
            psi.ArgumentList.Add("-m");
            psi.ArgumentList.Add("yt_dlp");
            psi.Environment["PYTHONPATH"] = pyDir;
            return psi;
        }

        return null;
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

        var psiBase = CreateYtDlpProcessStartInfo(settings);
        if (psiBase is not null)
        {
            var hasFfmpeg = !string.IsNullOrWhiteSpace(FindFfmpegExecutable(settings));
            try
            {
                DiagnosticLogger.LogItem(template, "VideoProbe", $"yt-dlp meta sorgusu başlıyor | Url={url} | HasFfmpeg={hasFfmpeg}");
                var json = await RunYtDlpMetadataJsonAsync(psiBase, url, settings, template, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    ParseYtDlpMetadataJson(json, hasFfmpeg, result);
                    result.Success = true;
                    DiagnosticLogger.LogItem(template, "VideoProbe",
                        $"yt-dlp meta başarılı | Title='{result.VideoTitle}' | Formats={result.VideoFormats.Count} | JsonLen={json.Length}");
                    return result;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                DiagnosticLogger.LogException("VideoProbe", ex, template, $"yt-dlp meta hatası ({url})");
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
            FormatSelector = "bestvideo[vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[ext=mp4]+bestaudio[ext=m4a]/bestvideo+bestaudio/best[ext=mp4]/best",
            Extension = "mp4",
            Resolution = "Auto",
            EstimatedBytes = bestSingleOrMergedSize,
            RequiresFfmpeg = true,
            DisplayName = "En İyi Kalite (Otomatik MP4)"
        });

        // Always expose all video heights (e.g. 2160p, 1080p, 720p, 480p, 360p) — FFmpeg is auto-installed if merging is needed
        var heights = rawFormats
            .Where(f => f.HasVideo && f.Height >= 144)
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

            // Always preserve merge selector so HD works seamlessly once FFmpeg is available
            string selector = $"bestvideo[height<={h}][vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[height<={h}][ext=mp4]+bestaudio[ext=m4a]/bestvideo[height<={h}]+bestaudio/best[height<={h}]/best";

            formats.Add(new VideoFormatInfo
            {
                FormatSelector = selector,
                DirectUrl = bestForH.HasAudio ? bestForH.Url : string.Empty,
                Extension = "mp4",
                Resolution = $"{h}p",
                Height = h,
                EstimatedBytes = est,
                RequiresFfmpeg = !(bestForH.HasAudio),
                DisplayName = $"{label} MP4{sizeStr}"
            });
        }

        // Audio-only options — always available (FFmpeg auto-installed on demand for MP3)
        string audioSizeStr = bestAudioSize > 0 ? $" (~{CategoryClassifier.FormatBytes(bestAudioSize)})" : "";
        formats.Add(new VideoFormatInfo
        {
            FormatSelector = "__AUDIO_MP3__",
            Extension = "mp3",
            IsAudioOnly = true,
            RequiresFfmpeg = true,
            EstimatedBytes = bestAudioSize > 0 ? bestAudioSize : -1,
            DisplayName = $"Sadece Ses - MP3{audioSizeStr}"
        });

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

    public static List<VideoFormatInfo> CreateStandardPresets() =>
    [
        new() { FormatSelector = "bestvideo[vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[ext=mp4]+bestaudio[ext=m4a]/bestvideo+bestaudio/best[ext=mp4]/best", Extension = "mp4", Resolution = "Auto", RequiresFfmpeg = true, DisplayName = "En İyi Kalite (Otomatik MP4)" },
        new() { FormatSelector = "bestvideo[height<=1080][vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[height<=1080][ext=mp4]+bestaudio[ext=m4a]/bestvideo[height<=1080]+bestaudio/best[height<=1080]/best", Extension = "mp4", Resolution = "1080p", Height = 1080, RequiresFfmpeg = true, DisplayName = "1080p Full HD MP4" },
        new() { FormatSelector = "bestvideo[height<=720][vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[height<=720][ext=mp4]+bestaudio[ext=m4a]/bestvideo[height<=720]+bestaudio/best[height<=720]/best", Extension = "mp4", Resolution = "720p", Height = 720, RequiresFfmpeg = true, DisplayName = "720p HD MP4" },
        new() { FormatSelector = "bestvideo[height<=480][vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[height<=480][ext=mp4]+bestaudio[ext=m4a]/bestvideo[height<=480]+bestaudio/best[height<=480]/best", Extension = "mp4", Resolution = "480p", Height = 480, RequiresFfmpeg = true, DisplayName = "480p MP4" },
        new() { FormatSelector = "best[height<=360][ext=mp4]/bestvideo[height<=360][vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[height<=360]+bestaudio/best[height<=360]/best", Extension = "mp4", Resolution = "360p", Height = 360, DisplayName = "360p MP4" },
        new() { FormatSelector = "__AUDIO_MP3__", Extension = "mp3", IsAudioOnly = true, RequiresFfmpeg = true, DisplayName = "Sadece Ses - MP3" },
        new() { FormatSelector = "bestaudio[ext=m4a]/bestaudio", Extension = "m4a", IsAudioOnly = true, DisplayName = "Sadece Ses - M4A" }
    ];

    public static bool ShouldSendCookiesFirst(string url, string? cookieHeader, string? jsRuntimeSpec)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader))
            return false;
        // On YouTube without a JS runtime, passing Cookie: disables anonymous fallback clients and causes format errors
        if (IsYouTubeUrl(url) && string.IsNullOrWhiteSpace(jsRuntimeSpec))
            return false;
        return true;
    }

    public static void AppendCommonYtDlpNetworkArgs(
        ProcessStartInfo psi,
        AppSettings settings,
        string? jsRuntimeSpec,
        string? userAgent,
        string? referer,
        string? cookieHeader,
        bool includeAuthHeaders)
    {
        if (!string.IsNullOrWhiteSpace(jsRuntimeSpec) &&
            !psi.FileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) &&
            !psi.FileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("--js-runtimes");
            psi.ArgumentList.Add(jsRuntimeSpec);
        }

        if (includeAuthHeaders)
        {
            var ua = !string.IsNullOrWhiteSpace(userAgent) ? userAgent : settings.CustomUserAgent;
            if (!string.IsNullOrWhiteSpace(ua))
            {
                psi.ArgumentList.Add("--user-agent");
                psi.ArgumentList.Add(ua);
            }
            if (!string.IsNullOrWhiteSpace(referer))
            {
                psi.ArgumentList.Add("--referer");
                psi.ArgumentList.Add(referer);
            }
            if (!string.IsNullOrWhiteSpace(cookieHeader))
            {
                psi.ArgumentList.Add("--add-header");
                psi.ArgumentList.Add($"Cookie:{cookieHeader}");
            }
        }
    }

    private static async Task<string> RunYtDlpMetadataJsonAsync(
        ProcessStartInfo psiTemplate,
        string url,
        AppSettings settings,
        DownloadItem? template,
        CancellationToken ct)
    {
        var jsRuntime = FindJsRuntimeSpec();
        bool tryAuthFirst = ShouldSendCookiesFirst(url, template?.CookieHeader, jsRuntime);

        try
        {
            return await ExecuteMetadataOnceAsync(psiTemplate, url, settings, template, jsRuntime, includeAuthHeaders: tryAuthFirst, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception firstEx)
        {
            // Flip auth strategy on fallback (e.g. if Cookie+UA broke YouTube format extraction -> retry cleanly without them,
            // or if anonymous YouTube needed Sign-in cookies -> retry with Cookie+UA)
            bool fallbackAuth = !tryAuthFirst && (!string.IsNullOrWhiteSpace(template?.CookieHeader) || !string.IsNullOrWhiteSpace(template?.Referer));
            if (!tryAuthFirst && !fallbackAuth)
                throw;

            DiagnosticLogger.LogItem(template, "VideoProbe",
                $"İlk meta sorgusu başarısız ({firstEx.Message}). Alternatif Auth={fallbackAuth} ile yeniden deneniyor...");
            return await ExecuteMetadataOnceAsync(psiTemplate, url, settings, template, jsRuntime, includeAuthHeaders: fallbackAuth, ct).ConfigureAwait(false);
        }
    }

    private static async Task<string> ExecuteMetadataOnceAsync(
        ProcessStartInfo psiTemplate,
        string url,
        AppSettings settings,
        DownloadItem? template,
        string? jsRuntime,
        bool includeAuthHeaders,
        CancellationToken ct)
    {
        var psi = CreateYtDlpProcessStartInfo(settings) ?? psiTemplate;
        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--dump-single-json");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--no-check-certificates");

        AppendCommonYtDlpNetworkArgs(psi, settings, jsRuntime, template?.UserAgent, template?.Referer, template?.CookieHeader, includeAuthHeaders);
        psi.ArgumentList.Add(url);

        DiagnosticLogger.LogItem(template, "VideoProbe",
            $"CMD (Auth={includeAuthHeaders}, JS={jsRuntime ?? "none"}): {psi.FileName} {DiagnosticLogger.SanitizeCommandArgs(psi.ArgumentList)}");

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp başlatılamadı.");
        using var reg = ct.Register(() => { try { proc.Kill(entireProcessTree: true); } catch { } });

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            DiagnosticLogger.LogItem(template, "VideoProbe", $"yt-dlp meta ExitCode={proc.ExitCode} | StdErr={stderr.Trim()}");
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? $"yt-dlp çıkış kodu: {proc.ExitCode}" : stderr.Trim());
        }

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
