using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public sealed partial class VideoSiteDownloadEngine
{
    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        SpeedThrottler globalThrottler,
        SpeedThrottler itemThrottler,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        item.ErrorMessage = null;
        item.Status = DownloadStatus.Probing;
        onProgress?.Invoke(item);

        var psi = VideoSiteService.CreateYtDlpProcessStartInfo(settings);
        if (psi is null)
        {
            item.Status = DownloadStatus.Error;
            item.ErrorMessage = "Video motoru (yt-dlp) bulunamadı. Ayarlar veya Ekle penceresinden tek tıkla kurabilirsiniz.";
            onProgress?.Invoke(item);
            return;
        }

        var ffmpeg = VideoSiteService.FindFfmpegExecutable(settings);

        bool needsFfmpeg = item.AudioOnly ||
                           item.SelectedFormatSelector == "__AUDIO_MP3__" ||
                           (item.SelectedFormatSelector?.Contains('+') == true) ||
                           string.IsNullOrWhiteSpace(item.SelectedFormatSelector);

        // If user selected MP3 or HD merged format (e.g. 720p/1080p) and ffmpeg is missing, auto-install ffmpeg cleanly
        if (string.IsNullOrWhiteSpace(ffmpeg) && needsFfmpeg &&
            !psi.FileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) &&
            !psi.FileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                item.Description = string.IsNullOrWhiteSpace(item.Description) ? "Video dönüştürücü hazırlanıyor..." : item.Description;
                onProgress?.Invoke(item);
                ffmpeg = await new VideoSiteService().InstallFfmpegAsync(settings, null, ct).ConfigureAwait(false);
            }
            catch
            {
                // Continue gracefully: for single-file streams like 360p yt-dlp still works without ffmpeg
            }
        }

        var workDir = Path.Combine(settings.TempDirectory, $"yt_{item.Id}");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(item.SaveDirectory);

        var baseTitle = Path.GetFileNameWithoutExtension(item.FileName);
        if (string.IsNullOrWhiteSpace(baseTitle) || baseTitle.Equals("download", StringComparison.OrdinalIgnoreCase))
            baseTitle = "video";
        baseTitle = CategoryClassifier.SanitizeFileName(baseTitle);

        var outTemplate = Path.Combine(workDir, $"{baseTitle}.%(ext)s");

        psi.ArgumentList.Add("--newline");
        psi.ArgumentList.Add("--progress");
        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--continue");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--no-check-certificates");
        psi.ArgumentList.Add("--concurrent-fragments");
        psi.ArgumentList.Add(Math.Clamp(item.MaxConnections, 1, 16).ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(outTemplate);

        if (!string.IsNullOrWhiteSpace(ffmpeg))
        {
            psi.ArgumentList.Add("--ffmpeg-location");
            psi.ArgumentList.Add(Path.GetDirectoryName(ffmpeg)!);
        }

        long effectiveLimit = DetermineEffectiveRateLimit(itemThrottler.BytesPerSecond, globalThrottler.BytesPerSecond);
        if (effectiveLimit > 0)
        {
            psi.ArgumentList.Add("--limit-rate");
            psi.ArgumentList.Add($"{Math.Max(1024, effectiveLimit)}");
        }

        var ua = !string.IsNullOrWhiteSpace(item.UserAgent) ? item.UserAgent : settings.CustomUserAgent;
        if (!string.IsNullOrWhiteSpace(ua))
        {
            psi.ArgumentList.Add("--user-agent");
            psi.ArgumentList.Add(ua);
        }
        if (!string.IsNullOrWhiteSpace(item.Referer))
        {
            psi.ArgumentList.Add("--referer");
            psi.ArgumentList.Add(item.Referer);
        }
        if (!string.IsNullOrWhiteSpace(item.CookieHeader))
        {
            psi.ArgumentList.Add("--add-header");
            psi.ArgumentList.Add($"Cookie:{item.CookieHeader}");
        }

        if (item.AudioOnly || item.SelectedFormatSelector == "__AUDIO_MP3__")
        {
            if (!string.IsNullOrWhiteSpace(ffmpeg))
            {
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("bestaudio/best");
                psi.ArgumentList.Add("-x");
                psi.ArgumentList.Add("--audio-format");
                psi.ArgumentList.Add("mp3");
                psi.ArgumentList.Add("--audio-quality");
                psi.ArgumentList.Add("0");
            }
            else
            {
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("bestaudio[ext=m4a]/bestaudio");
            }
        }
        else
        {
            var fmt = !string.IsNullOrWhiteSpace(item.SelectedFormatSelector)
                ? item.SelectedFormatSelector
                : (!string.IsNullOrWhiteSpace(ffmpeg)
                    ? "bestvideo[ext=mp4]+bestaudio[ext=m4a]/bestvideo+bestaudio/best[ext=mp4]/best"
                    : "best[ext=mp4]/best");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add(fmt);
            if (!string.IsNullOrWhiteSpace(ffmpeg))
            {
                psi.ArgumentList.Add("--merge-output-format");
                psi.ArgumentList.Add("mp4");
            }
        }

        psi.ArgumentList.Add(item.EffectiveUrl);

        item.IsResumable = true;
        item.Status = DownloadStatus.Downloading;
        if (item.Segments.Count == 0)
            item.Segments.Add(new SegmentInfo { Index = 0, StartByte = 0, EndByte = 999, Status = SegmentStatus.Downloading });
        onProgress?.Invoke(item);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp başlatılamadı.");
        using var reg = ct.Register(() =>
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
        });

        var errLines = new List<string>();
        var errTask = Task.Run(async () =>
        {
            string? l;
            while ((l = await proc.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                if (!string.IsNullOrWhiteSpace(l))
                    errLines.Add(l);
            }
        });

        string? line;
        while ((line = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            if (ct.IsCancellationRequested) break;
            if (ParseProgressLine(line, item))
                onProgress?.Invoke(item);
        }

        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await errTask.ConfigureAwait(false); } catch { }

        if (ct.IsCancellationRequested)
        {
            item.Status = DownloadStatus.Paused;
            item.SpeedBytesPerSec = 0;
            if (item.Segments.Count > 0) item.Segments[0].Status = SegmentStatus.Paused;
            onProgress?.Invoke(item);
            return;
        }

        if (proc.ExitCode != 0)
        {
            item.Status = DownloadStatus.Error;
            item.SpeedBytesPerSec = 0;
            if (item.Segments.Count > 0) item.Segments[0].Status = SegmentStatus.Error;
            item.ErrorMessage = errLines.LastOrDefault() ?? $"yt-dlp hata kodu: {proc.ExitCode}";
            onProgress?.Invoke(item);
            return;
        }

        // Locate output file in workDir
        var producedFile = Directory.GetFiles(workDir)
            .Where(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();

        if (producedFile is null || !File.Exists(producedFile))
        {
            item.Status = DownloadStatus.Error;
            item.ErrorMessage = "İndirilen video dosyası bulunamadı.";
            onProgress?.Invoke(item);
            return;
        }

        var producedExt = Path.GetExtension(producedFile);
        var desiredName = Path.GetFileNameWithoutExtension(item.FileName) + producedExt;
        var finalDest = CategoryClassifier.ResolveUniquePath(item.SaveDirectory, desiredName, settings.DuplicateRule);
        item.FileName = Path.GetFileName(finalDest);
        item.Category = CategoryClassifier.Classify(item.FileName);

        if (File.Exists(finalDest))
            File.Delete(finalDest);
        File.Move(producedFile, finalDest);

        var fileLen = new FileInfo(finalDest).Length;
        item.TotalBytes = fileLen;
        item.DownloadedBytes = fileLen;
        item.SpeedBytesPerSec = 0;
        if (item.Segments.Count > 0)
        {
            item.Segments[0].StartByte = 0;
            item.Segments[0].EndByte = Math.Max(0, fileLen - 1);
            item.Segments[0].DownloadedBytes = fileLen;
            item.Segments[0].Status = SegmentStatus.Completed;
        }

        if (fileLen <= 256L * 1024 * 1024)
        {
            var (md5, sha256) = await SegmentedDownloadEngine.ComputeChecksumsAsync(finalDest, CancellationToken.None).ConfigureAwait(false);
            item.Md5 = md5;
            item.Sha256 = sha256;
        }

        try { Directory.Delete(workDir, recursive: true); } catch { }

        item.Status = DownloadStatus.Completed;
        item.CompletedAt = DateTime.Now;
        onProgress?.Invoke(item);
    }

    public static bool ParseProgressLine(string line, DownloadItem item)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;

        if (line.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase))
        {
            item.Status = DownloadStatus.Merging;
            item.SpeedBytesPerSec = 0;
            return true;
        }

        var m = YtDlpProgressRegex().Match(line);
        if (!m.Success)
            return false;

        if (!double.TryParse(m.Groups["pct"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct))
            return false;

        long totalBytes = ParseHumanBytes(m.Groups["size"].Value, m.Groups["sizeUnit"].Value);
        if (totalBytes > 0)
        {
            item.TotalBytes = totalBytes;
            item.DownloadedBytes = (long)(totalBytes * Math.Clamp(pct, 0, 100) / 100.0);
        }

        if (m.Groups["speed"].Success && m.Groups["speedUnit"].Success)
        {
            long speed = ParseHumanBytes(m.Groups["speed"].Value, m.Groups["speedUnit"].Value);
            if (speed >= 0) item.SpeedBytesPerSec = speed;
        }

        item.Status = DownloadStatus.Downloading;
        if (item.Segments.Count > 0 && item.TotalBytes > 0)
        {
            item.Segments[0].StartByte = 0;
            item.Segments[0].EndByte = item.TotalBytes - 1;
            item.Segments[0].DownloadedBytes = item.DownloadedBytes;
            item.Segments[0].SpeedBytesPerSec = item.SpeedBytesPerSec;
            item.Segments[0].Status = SegmentStatus.Downloading;
        }

        return true;
    }

    private static long ParseHumanBytes(string numStr, string unit)
    {
        if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return -1;

        double mult = unit.ToUpperInvariant() switch
        {
            "KIB" => 1024.0,
            "MIB" => 1024.0 * 1024.0,
            "GIB" => 1024.0 * 1024.0 * 1024.0,
            "KB" => 1000.0,
            "MB" => 1000.0 * 1000.0,
            "GB" => 1000.0 * 1000.0 * 1000.0,
            _ => 1.0
        };
        return (long)(val * mult);
    }

    private static long DetermineEffectiveRateLimit(long a, long b)
    {
        if (a > 0 && b > 0) return Math.Min(a, b);
        return Math.Max(a, b);
    }

    [GeneratedRegex(@"\[download\]\s+(?<pct>\d+(?:\.\d+)?)%\s+of\s+~?\s*(?<size>\d+(?:\.\d+)?)(?<sizeUnit>[KMG]?i?B)(?:\s+at\s+(?<speed>\d+(?:\.\d+)?)(?<speedUnit>[KMG]?i?B)/s)?", RegexOptions.IgnoreCase)]
    private static partial Regex YtDlpProgressRegex();
}
