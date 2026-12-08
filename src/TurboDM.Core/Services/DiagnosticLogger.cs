using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

/// <summary>
/// Thread-safe diagnostic logger and pinpoint crash/failure dump writer.
/// Writes rolling daily logs under AppData\TurboDM\Logs and rich structured .txt dumps on download errors.
/// </summary>
public static class DiagnosticLogger
{
    private static readonly Lock FileLock = new();
    private static bool _prunedThisSession;
    private static string _baseDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TurboDM");

    public static string LogsDirectory => Path.Combine(_baseDataDir, "Logs");
    public static string DumpsDirectory => Path.Combine(LogsDirectory, "dumps");
    public static string CurrentLogFilePath => Path.Combine(LogsDirectory, $"turbodm-{DateTime.Now:yyyyMMdd}.log");
    public static string LastFailureDumpPath => Path.Combine(LogsDirectory, "last-failure-dump.txt");

    public static void ConfigureBaseDirectory(string? baseDirectory)
    {
        lock (FileLock)
        {
            _baseDataDir = string.IsNullOrWhiteSpace(baseDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TurboDM")
                : baseDirectory;
            _prunedThisSession = false;
        }
    }

    public static void Log(string category, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{category}] {message}";
        WriteLogLine(line);
    }

    public static void LogItem(DownloadItem? item, string category, string message)
    {
        var itemLine = $"[{DateTime.Now:HH:mm:ss.fff}] [{category}] {message}";
        item?.AppendDiagnostic(itemLine);

        var shortId = item is null || string.IsNullOrWhiteSpace(item.Id)
            ? "-"
            : item.Id[..Math.Min(8, item.Id.Length)];
        WriteLogLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{category}] [item:{shortId}] {message}");
    }

    public static void LogException(string category, Exception ex, DownloadItem? item = null, string? context = null)
    {
        var prefix = string.IsNullOrWhiteSpace(context) ? string.Empty : $"{context} | ";
        var detail = $"{prefix}{ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}\n{ex}";
        LogItem(item, category, detail);
    }

    public static string DescribeCookie(string? cookie)
    {
        if (string.IsNullOrWhiteSpace(cookie))
            return "none";

        int keyCount = cookie.Split(';', StringSplitOptions.RemoveEmptyEntries).Length;
        return $"present (len={cookie.Length}, keys={keyCount})";
    }

    public static string SanitizeCommandArgs(IEnumerable<string> args)
    {
        var list = args.ToList();
        var sb = new StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(' ');
            var arg = list[i];

            if (arg.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
            {
                var val = arg[7..];
                arg = $"Cookie:<REDACTED len={val.Length}>";
            }
            else if (arg.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
            {
                arg = "Authorization:<REDACTED>";
            }
            else if (arg.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
            {
                arg = "Proxy-Authorization:<REDACTED>";
            }

            sb.Append(arg.Contains(' ') ? $"\"{arg}\"" : arg);
        }
        return sb.ToString();
    }

    public static string BuildItemDumpText(
        DownloadItem item,
        AppSettings settings,
        Exception? ex = null,
        string? reason = null)
    {
        var sb = new StringBuilder(4096);
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "1.2.2";
        var ytDlp = VideoSiteService.FindYtDlpExecutable(settings);
        var ffmpeg = VideoSiteService.FindFfmpegExecutable(settings);
        var ffprobe = ResolveSiblingTool(ffmpeg, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        var jsRuntime = VideoSiteService.FindJsRuntimeSpec();

        sb.AppendLine("================================================================================");
        sb.AppendLine($"TURBODM PINPOINT HATA / TANI DÖKÜMÜ (DIAGNOSTIC DUMP)");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"GeneratedLocal   : {DateTime.Now:O}");
        sb.AppendLine($"GeneratedUtc     : {DateTime.UtcNow:O}");
        sb.AppendLine($"Reason           : {reason ?? (item.Status == DownloadStatus.Error ? "DownloadError" : "ManualSnapshot")}");
        sb.AppendLine();

        sb.AppendLine("--- [1] ORTAM & ARAÇLAR (ENVIRONMENT & TOOLS) ---");
        sb.AppendLine($"AppVersion       : {version}");
        sb.AppendLine($"OS               : {Environment.OSVersion} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime          : {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"ProcessPath      : {Environment.ProcessPath ?? "unknown"}");
        sb.AppendLine($"BaseDirectory    : {AppContext.BaseDirectory}");
        sb.AppendLine($"ToolsDirectory   : {VideoSiteService.ToolsDirectory}");
        sb.AppendLine($"LogsDirectory    : {LogsDirectory}");
        sb.AppendLine($"yt-dlp           : {DescribeFilePath(ytDlp)}");
        sb.AppendLine($"ffmpeg           : {DescribeFilePath(ffmpeg)}");
        sb.AppendLine($"ffprobe          : {DescribeFilePath(ffprobe)}");
        sb.AppendLine($"JS Runtime       : {jsRuntime ?? "<NONE FOUND>"}");
        sb.AppendLine($"ProxyMode        : {settings.ProxyMode} ({settings.ProxyHost}:{settings.ProxyPort})");
        sb.AppendLine($"ConnectTimeout   : {settings.ConnectTimeoutSeconds}s | MaxRetries: {settings.MaxRetries}");
        sb.AppendLine();

        sb.AppendLine("--- [2] İNDİRME ÖĞESİ DURUMU (ITEM STATE) ---");
        sb.AppendLine($"Id               : {item.Id}");
        sb.AppendLine($"Status           : {item.Status}");
        sb.AppendLine($"TransientDetail  : {item.TransientStatusDetail ?? "<none>"}");
        sb.AppendLine($"ErrorMessage     : {item.ErrorMessage ?? "<none>"}");
        sb.AppendLine($"Url              : {item.Url}");
        sb.AppendLine($"FinalUrl         : {item.FinalUrl ?? "<same>"}");
        sb.AppendLine($"FileName         : {item.FileName}");
        sb.AppendLine($"SaveDirectory    : {item.SaveDirectory}");
        sb.AppendLine($"DestinationPath  : {item.DestinationPath} (Exists={File.Exists(item.DestinationPath)})");
        sb.AppendLine($"TempPartPath     : {item.TempPartPath} (Exists={File.Exists(item.TempPartPath)})");
        sb.AppendLine($"Category         : {item.Category}");
        sb.AppendLine($"IsVideoPage      : {item.IsVideoPage} | IsHlsStream: {item.IsHlsStream} | AudioOnly: {item.AudioOnly}");
        sb.AppendLine($"FormatSelector   : {item.SelectedFormatSelector ?? "<default>"}");
        sb.AppendLine($"Progress         : {item.DownloadedBytes} / {item.TotalBytes} bytes ({item.ProgressPercent:0.##}%)");
        sb.AppendLine($"IsResumable      : {item.IsResumable} | MaxConnections: {item.MaxConnections} | SpeedLimit: {item.SpeedLimitBytesPerSec}");
        sb.AppendLine($"ContentType      : {item.ContentType ?? "<none>"} | ETag: {item.ETag ?? "<none>"}");
        sb.AppendLine($"Referer          : {item.Referer ?? "<none>"}");
        sb.AppendLine($"UserAgent        : {item.UserAgent ?? "<default/settings>"}");
        sb.AppendLine($"CookieHeader     : {DescribeCookie(item.CookieHeader)}");
        sb.AppendLine($"CustomHeaderKeys : {(item.CustomHeaders.Count > 0 ? string.Join(", ", item.CustomHeaders.Keys) : "<none>")}");
        if (item.IsHlsStream)
            sb.AppendLine($"HLS Segments     : {item.HlsCompletedSegments} / {item.HlsTotalSegments}");
        sb.AppendLine();

        sb.AppendLine("--- [3] SEGMENT TABLOSU (SEGMENTS) ---");
        var segs = item.Segments.ToList();
        if (segs.Count == 0)
        {
            sb.AppendLine("<no segments>");
        }
        else
        {
            foreach (var s in segs.Take(64))
            {
                sb.AppendLine($"  #{s.Index,-3} Range=[{s.StartByte}..{s.EndByte}] Downloaded={s.DownloadedBytes} Status={s.Status} LastError={s.LastError ?? "-"}");
            }
            if (segs.Count > 64)
                sb.AppendLine($"  ... ({segs.Count - 64} more segments truncated)");
        }
        sb.AppendLine();

        if (ex is not null)
        {
            sb.AppendLine("--- [4] İSTİSNA YIĞINI (EXCEPTION DETAILS) ---");
            sb.AppendLine(ex.ToString());
            sb.AppendLine();
        }

        sb.AppendLine("--- [5] İŞLEM ADIM LOGU (ITEM DIAGNOSTIC TRACE) ---");
        var trace = item.GetDiagnosticSnapshot();
        if (trace.Count == 0)
        {
            sb.AppendLine("<no item trace entries yet>");
        }
        else
        {
            foreach (var line in trace)
                sb.AppendLine(line);
        }
        sb.AppendLine();

        sb.AppendLine("--- [6] SİSTEM GENEL LOG SONU (ROLLING LOG TAIL) ---");
        foreach (var tail in ReadRollingLogTail(60))
            sb.AppendLine(tail);

        return sb.ToString();
    }

    public static string WriteFailureDump(
        DownloadItem item,
        AppSettings settings,
        Exception? ex = null,
        string? reason = null)
    {
        try
        {
            var dumpText = BuildItemDumpText(item, settings, ex, reason);
            var shortId = string.IsNullOrWhiteSpace(item.Id) ? "unknown" : item.Id[..Math.Min(8, item.Id.Length)];
            var fileName = $"fail_{DateTime.Now:yyyyMMdd_HHmmss}_{shortId}.txt";

            string fullPath;
            lock (FileLock)
            {
                Directory.CreateDirectory(DumpsDirectory);
                fullPath = Path.Combine(DumpsDirectory, fileName);
                File.WriteAllText(fullPath, dumpText, Encoding.UTF8);
                File.WriteAllText(LastFailureDumpPath, dumpText, Encoding.UTF8);
            }

            item.LastDumpPath = fullPath;
            LogItem(item, "Dump", $"Hata dökümü oluşturuldu: {fullPath}");
            return fullPath;
        }
        catch (Exception dumpEx)
        {
            Debug.WriteLine($"Diagnostic dump failed: {dumpEx}");
            return string.Empty;
        }
    }

    public static string WriteSystemSnapshotDump(
        IEnumerable<DownloadItem> items,
        AppSettings settings,
        string? reason = null)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("================================================================================");
        sb.AppendLine("TURBODM SİSTEM ANLIK TANI DÖKÜMÜ (SYSTEM SNAPSHOT)");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"GeneratedLocal : {DateTime.Now:O}");
        sb.AppendLine($"Reason         : {reason ?? "ManualUserSnapshot"}");
        sb.AppendLine($"OS             : {Environment.OSVersion} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime        : {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"ProcessPath    : {Environment.ProcessPath ?? "unknown"}");
        sb.AppendLine($"yt-dlp         : {DescribeFilePath(VideoSiteService.FindYtDlpExecutable(settings))}");
        sb.AppendLine($"ffmpeg         : {DescribeFilePath(VideoSiteService.FindFfmpegExecutable(settings))}");
        sb.AppendLine($"JS Runtime     : {VideoSiteService.FindJsRuntimeSpec() ?? "<NONE FOUND>"}");
        sb.AppendLine();
        sb.AppendLine("--- RECENT / FAILED DOWNLOADS ---");
        foreach (var it in items.Take(20))
        {
            sb.AppendLine($"* [{it.Status}] {it.FileName} | Url={it.Url} | Bytes={it.DownloadedBytes}/{it.TotalBytes} | Fmt={it.SelectedFormatSelector ?? "-"} | Err={it.ErrorMessage ?? "-"}");
        }
        sb.AppendLine();
        sb.AppendLine("--- SYSTEM LOG TAIL ---");
        foreach (var line in ReadRollingLogTail(100))
            sb.AppendLine(line);

        lock (FileLock)
        {
            Directory.CreateDirectory(DumpsDirectory);
            var file = Path.Combine(DumpsDirectory, $"snapshot_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
            return file;
        }
    }

    public static List<string> ReadRollingLogTail(int maxLines)
    {
        try
        {
            var path = CurrentLogFilePath;
            if (!File.Exists(path))
                return ["<log file not created yet>"];

            lock (FileLock)
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                return lines.TakeLast(Math.Max(1, maxLines)).ToList();
            }
        }
        catch (Exception ex)
        {
            return [$"<failed reading log tail: {ex.Message}>"];
        }
    }

    private static string? ResolveSiblingTool(string? ffmpegPath, string siblingName)
    {
        if (!string.IsNullOrWhiteSpace(ffmpegPath))
        {
            var dir = Path.GetDirectoryName(ffmpegPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var cand = Path.Combine(dir, siblingName);
                if (File.Exists(cand)) return cand;
            }
        }
        var toolsCand = Path.Combine(VideoSiteService.ToolsDirectory, siblingName);
        return File.Exists(toolsCand) ? toolsCand : null;
    }

    private static string DescribeFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "<NOT FOUND>";
        try
        {
            var info = new FileInfo(path);
            return info.Exists
                ? $"{path} (size={info.Length} bytes, modified={info.LastWriteTime:yyyy-MM-dd HH:mm:ss})"
                : $"{path} (MISSING ON DISK)";
        }
        catch (Exception ex)
        {
            return $"{path} (stat error: {ex.Message})";
        }
    }

    private static void WriteLogLine(string line)
    {
        try
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(LogsDirectory);
                if (!_prunedThisSession)
                {
                    _prunedThisSession = true;
                    PruneOldFilesUnlocked();
                }
                File.AppendAllText(CurrentLogFilePath, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash download execution
        }
    }

    private static void PruneOldFilesUnlocked()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-14);
            foreach (var f in Directory.GetFiles(LogsDirectory, "turbodm-*.log"))
            {
                if (File.GetLastWriteTime(f) < cutoff)
                    try { File.Delete(f); } catch { }
            }

            if (Directory.Exists(DumpsDirectory))
            {
                var dumps = new DirectoryInfo(DumpsDirectory)
                    .GetFiles("*.txt")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(30);
                foreach (var old in dumps)
                    try { old.Delete(); } catch { }
            }
        }
        catch { }
    }
}
