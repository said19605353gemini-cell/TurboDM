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
        item.TransientStatusDetail = "Video hazırlanıyor...";
        item.Status = DownloadStatus.Probing;
        onProgress?.Invoke(item);

        var probePsi = VideoSiteService.CreateYtDlpProcessStartInfo(settings);
        if (probePsi is null && string.IsNullOrWhiteSpace(settings.CustomYtDlpPath))
        {
            try
            {
                item.TransientStatusDetail = "Video motoru (yt-dlp) indiriliyor...";
                onProgress?.Invoke(item);
                var ytProgress = new Progress<double>(pct =>
                {
                    item.TransientStatusDetail = $"Video motoru (yt-dlp) kuruluyor: %{pct:0}";
                    onProgress?.Invoke(item);
                });
                await new VideoSiteService().InstallYtDlpAsync(settings, ytProgress, ct).ConfigureAwait(false);
                probePsi = VideoSiteService.CreateYtDlpProcessStartInfo(settings);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                item.TransientStatusDetail = null;
                item.Status = DownloadStatus.Paused;
                item.SpeedBytesPerSec = 0;
                onProgress?.Invoke(item);
                return;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.LogException("YtDlpInstall", ex, item, "Otomatik yt-dlp kurulumu başarısız oldu");
                item.TransientStatusDetail = null;
                item.Status = DownloadStatus.Error;
                item.ErrorMessage = $"Video motoru (yt-dlp) kurulamadı: {ex.Message}";
                onProgress?.Invoke(item);
                return;
            }
        }

        if (probePsi is null)
        {
            item.TransientStatusDetail = null;
            item.Status = DownloadStatus.Error;
            item.ErrorMessage = "Video motoru (yt-dlp) bulunamadı. Ayarlar veya Ekle penceresinden tek tıkla kurabilirsiniz.";
            DiagnosticLogger.LogItem(item, "VideoEngine", item.ErrorMessage);
            onProgress?.Invoke(item);
            return;
        }

        bool isBatchShim = probePsi.FileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                           probePsi.FileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

        var ffmpeg = VideoSiteService.FindFfmpegExecutable(settings);
        bool isMp3 = item.AudioOnly || item.SelectedFormatSelector == "__AUDIO_MP3__";
        bool needsFfmpeg = isMp3 ||
                           (item.SelectedFormatSelector?.Contains('+') == true) ||
                           string.IsNullOrWhiteSpace(item.SelectedFormatSelector);

        string? ffmpegInstallError = null;
        if (string.IsNullOrWhiteSpace(ffmpeg) && needsFfmpeg && !isBatchShim)
        {
            try
            {
                item.TransientStatusDetail = "Video dönüştürücü (FFmpeg) indiriliyor...";
                onProgress?.Invoke(item);
                var ffProgress = new Progress<double>(pct =>
                {
                    item.TransientStatusDetail = $"Video dönüştürücü kuruluyor: %{pct:0}";
                    onProgress?.Invoke(item);
                });
                ffmpeg = await new VideoSiteService().InstallFfmpegAsync(settings, ffProgress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                item.TransientStatusDetail = null;
                item.Status = DownloadStatus.Paused;
                item.SpeedBytesPerSec = 0;
                onProgress?.Invoke(item);
                return;
            }
            catch (Exception ex)
            {
                ffmpegInstallError = ex.Message;
                DiagnosticLogger.LogException("FFmpegInstall", ex, item, "Otomatik FFmpeg kurulumu başarısız oldu");
            }
        }

        item.TransientStatusDetail = null;
        var workDir = Path.Combine(settings.TempDirectory, $"yt_{item.Id}");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(item.SaveDirectory);

        bool genericName = IsGenericVideoFileName(item.FileName);
        string outTemplate;
        if (genericName && !isBatchShim)
        {
            outTemplate = Path.Combine(workDir, "%(title).120B.%(ext)s");
        }
        else
        {
            var baseTitle = Path.GetFileNameWithoutExtension(item.FileName);
            if (string.IsNullOrWhiteSpace(baseTitle))
                baseTitle = "video";
            baseTitle = CategoryClassifier.SanitizeFileName(baseTitle);
            outTemplate = Path.Combine(workDir, $"{baseTitle}.%(ext)s");
        }

        long effectiveLimit = DetermineEffectiveRateLimit(itemThrottler.BytesPerSecond, globalThrottler.BytesPerSecond);
        var jsRuntime = VideoSiteService.FindJsRuntimeSpec();
        bool tryAuthFirst = VideoSiteService.ShouldSendCookiesFirst(item.EffectiveUrl, item.CookieHeader, jsRuntime);

        DiagnosticLogger.LogItem(item, "VideoEngine",
            $"Araçlar | yt-dlp={probePsi.FileName} | ffmpeg={ffmpeg ?? "<NONE>"} | JS={jsRuntime ?? "<NONE>"} | " +
            $"GenericName={genericName} | AuthFirst={tryAuthFirst} | FormatSel={item.SelectedFormatSelector ?? "<auto>"}");

        item.IsResumable = true;
        item.Status = DownloadStatus.Downloading;
        if (item.Segments.Count == 0)
            item.Segments.Add(new SegmentInfo { Index = 0, StartByte = 0, EndByte = 999, Status = SegmentStatus.Downloading });
        onProgress?.Invoke(item);

        var (exitCode, errLines) = await ExecuteDownloadOnceAsync(
            item, settings, outTemplate, ffmpeg, jsRuntime, effectiveLimit,
            includeAuthHeaders: tryAuthFirst, isBatchShim, onProgress, ct).ConfigureAwait(false);

        if (!ct.IsCancellationRequested && exitCode != 0)
        {
            bool fallbackAuth = !tryAuthFirst && (!string.IsNullOrWhiteSpace(item.CookieHeader) || !string.IsNullOrWhiteSpace(item.Referer));
            if (tryAuthFirst || fallbackAuth)
            {
                DiagnosticLogger.LogItem(item, "VideoEngine",
                    $"Deneme 1 başarısız (Exit={exitCode}, SonHata={errLines.LastOrDefault() ?? "-"}). Deneme 2 (Auth={fallbackAuth}) başlıyor...");
                item.TransientStatusDetail = fallbackAuth ? "Kimlik bilgileriyle yeniden deneniyor..." : "Alternatif modda yeniden deneniyor...";
                onProgress?.Invoke(item);
                (exitCode, errLines) = await ExecuteDownloadOnceAsync(
                    item, settings, outTemplate, ffmpeg, jsRuntime, effectiveLimit,
                    includeAuthHeaders: fallbackAuth, isBatchShim, onProgress, ct).ConfigureAwait(false);
            }
        }

        item.TransientStatusDetail = null;

        if (ct.IsCancellationRequested)
        {
            item.Status = DownloadStatus.Paused;
            item.SpeedBytesPerSec = 0;
            if (item.Segments.Count > 0) item.Segments[0].Status = SegmentStatus.Paused;
            onProgress?.Invoke(item);
            return;
        }

        if (exitCode != 0)
        {
            item.Status = DownloadStatus.Error;
            item.SpeedBytesPerSec = 0;
            if (item.Segments.Count > 0) item.Segments[0].Status = SegmentStatus.Error;
            var rawErr = errLines.LastOrDefault() ?? $"yt-dlp hata kodu: {exitCode}";
            item.ErrorMessage = !string.IsNullOrWhiteSpace(ffmpegInstallError) && string.IsNullOrWhiteSpace(ffmpeg)
                ? $"{rawErr} (FFmpeg kurulamadı: {ffmpegInstallError})"
                : rawErr;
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
            var foundFiles = Directory.Exists(workDir) ? Directory.GetFiles(workDir).Select(Path.GetFileName).ToArray() : [];
            item.Status = DownloadStatus.Error;
            item.ErrorMessage = "İndirilen video dosyası bulunamadı.";
            DiagnosticLogger.LogItem(item, "VideoEngine", $"workDir içi çıktı bulunamadı ({workDir}): [{string.Join(", ", foundFiles)}]");
            onProgress?.Invoke(item);
            return;
        }

        DiagnosticLogger.LogItem(item, "VideoEngine", $"Üretilen geçici dosya: {producedFile} ({new FileInfo(producedFile).Length} bytes)");

        var producedExt = Path.GetExtension(producedFile);
        var resolvedBase = genericName
            ? CategoryClassifier.SanitizeFileName(Path.GetFileNameWithoutExtension(producedFile))
            : CategoryClassifier.SanitizeFileName(Path.GetFileNameWithoutExtension(item.FileName));
        if (string.IsNullOrWhiteSpace(resolvedBase))
            resolvedBase = "video";

        var desiredName = resolvedBase + producedExt;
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

    private static async Task<(int ExitCode, List<string> ErrLines)> ExecuteDownloadOnceAsync(
        DownloadItem item,
        AppSettings settings,
        string outTemplate,
        string? ffmpeg,
        string? jsRuntime,
        long effectiveLimit,
        bool includeAuthHeaders,
        bool isBatchShim,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        var psi = VideoSiteService.CreateYtDlpProcessStartInfo(settings)
            ?? throw new InvalidOperationException("yt-dlp başlatılamadı.");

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

        bool hasFfmpeg = !string.IsNullOrWhiteSpace(ffmpeg);
        if (hasFfmpeg)
        {
            psi.ArgumentList.Add("--ffmpeg-location");
            psi.ArgumentList.Add(Path.GetDirectoryName(ffmpeg!)!);
        }

        if (effectiveLimit > 0)
        {
            psi.ArgumentList.Add("--limit-rate");
            psi.ArgumentList.Add($"{Math.Max(1024, effectiveLimit)}");
        }

        VideoSiteService.AppendCommonYtDlpNetworkArgs(
            psi, settings, jsRuntime, item.UserAgent, item.Referer, item.CookieHeader, includeAuthHeaders);

        if (item.AudioOnly || item.SelectedFormatSelector == "__AUDIO_MP3__")
        {
            if (hasFfmpeg && (item.SelectedFormatSelector == "__AUDIO_MP3__" || item.SelectedFormatSelector is null))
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
                psi.ArgumentList.Add(AdaptFormatSelector(item.SelectedFormatSelector, audioOnly: true, hasFfmpeg));
            }
        }
        else
        {
            var fmt = AdaptFormatSelector(item.SelectedFormatSelector, audioOnly: false, hasFfmpeg);
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add(fmt);
            if (hasFfmpeg)
            {
                psi.ArgumentList.Add("--merge-output-format");
                psi.ArgumentList.Add("mp4");
            }
        }

        psi.ArgumentList.Add(item.EffectiveUrl);

        DiagnosticLogger.LogItem(item, "yt-dlp",
            $"EXEC (Auth={includeAuthHeaders}): {psi.FileName} {DiagnosticLogger.SanitizeCommandArgs(psi.ArgumentList)}");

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
                {
                    errLines.Add(l);
                    DiagnosticLogger.LogItem(item, "yt-dlp STDERR", l);
                }
            }
        });

        string? line;
        while ((line = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            if (ct.IsCancellationRequested) break;
            if (!line.StartsWith("[download]", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Destination:", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("100%", StringComparison.OrdinalIgnoreCase))
            {
                DiagnosticLogger.LogItem(item, "yt-dlp STDOUT", line);
            }
            if (ParseProgressLine(line, item))
                onProgress?.Invoke(item);
        }

        await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await errTask.ConfigureAwait(false); } catch { }
        DiagnosticLogger.LogItem(item, "yt-dlp", $"EXIT CODE={proc.ExitCode} | ErrLines={errLines.Count}");
        return (proc.ExitCode, errLines);
    }

    public static bool IsGenericVideoFileName(string? fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(stem)) return true;
        return stem.Equals("watch", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("video", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("download", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("shorts", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("embed", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("index", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("playlist", StringComparison.OrdinalIgnoreCase);
    }

    public static string AdaptFormatSelector(string? rawSelector, bool audioOnly, bool hasFfmpeg)
    {
        if (audioOnly || rawSelector == "__AUDIO_MP3__")
        {
            if (!string.IsNullOrWhiteSpace(rawSelector) && rawSelector != "__AUDIO_MP3__")
                return rawSelector;
            return "bestaudio[ext=m4a]/bestaudio/best";
        }

        if (hasFfmpeg)
        {
            return !string.IsNullOrWhiteSpace(rawSelector)
                ? rawSelector
                : "bestvideo[vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[ext=mp4]+bestaudio[ext=m4a]/bestvideo+bestaudio/best[ext=mp4]/best";
        }

        if (!string.IsNullOrWhiteSpace(rawSelector) && !rawSelector.Contains('+'))
            return rawSelector;

        var hMatch = HeightConstraintRegex().Match(rawSelector ?? string.Empty);
        if (hMatch.Success)
        {
            var h = hMatch.Groups[1].Value;
            return $"best[height<={h}][ext=mp4]/best[height<={h}]/best[ext=mp4]/best";
        }

        return "best[ext=mp4]/best";
    }

    public static bool ParseProgressLine(string line, DownloadItem item)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;

        if (line.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase))
        {
            item.Status = DownloadStatus.Merging;
            item.TransientStatusDetail = "Ses ve video birleştiriliyor...";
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

        item.TransientStatusDetail = null;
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

    [GeneratedRegex(@"\[height<=(\d+)\]", RegexOptions.IgnoreCase)]
    private static partial Regex HeightConstraintRegex();

    [GeneratedRegex(@"\[download\]\s+(?<pct>\d+(?:\.\d+)?)%\s+of\s+~?\s*(?<size>\d+(?:\.\d+)?)(?<sizeUnit>[KMG]?i?B)(?:\s+at\s+(?<speed>\d+(?:\.\d+)?)(?<speedUnit>[KMG]?i?B)/s)?", RegexOptions.IgnoreCase)]
    private static partial Regex YtDlpProgressRegex();
}
