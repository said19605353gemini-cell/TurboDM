using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public static class CategoryClassifier
{
    private static readonly Dictionary<string, DownloadCategory> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // Compressed
        [".zip"] = DownloadCategory.Compressed,
        [".rar"] = DownloadCategory.Compressed,
        [".7z"] = DownloadCategory.Compressed,
        [".tar"] = DownloadCategory.Compressed,
        [".gz"] = DownloadCategory.Compressed,
        [".bz2"] = DownloadCategory.Compressed,
        [".xz"] = DownloadCategory.Compressed,
        [".zst"] = DownloadCategory.Compressed,
        [".iso"] = DownloadCategory.Compressed,
        [".cab"] = DownloadCategory.Compressed,

        // Documents
        [".pdf"] = DownloadCategory.Documents,
        [".doc"] = DownloadCategory.Documents,
        [".docx"] = DownloadCategory.Documents,
        [".xls"] = DownloadCategory.Documents,
        [".xlsx"] = DownloadCategory.Documents,
        [".ppt"] = DownloadCategory.Documents,
        [".pptx"] = DownloadCategory.Documents,
        [".txt"] = DownloadCategory.Documents,
        [".rtf"] = DownloadCategory.Documents,
        [".csv"] = DownloadCategory.Documents,
        [".epub"] = DownloadCategory.Documents,
        [".md"] = DownloadCategory.Documents,
        [".odt"] = DownloadCategory.Documents,

        // Music
        [".mp3"] = DownloadCategory.Music,
        [".flac"] = DownloadCategory.Music,
        [".wav"] = DownloadCategory.Music,
        [".aac"] = DownloadCategory.Music,
        [".ogg"] = DownloadCategory.Music,
        [".m4a"] = DownloadCategory.Music,
        [".wma"] = DownloadCategory.Music,
        [".opus"] = DownloadCategory.Music,

        // Programs
        [".exe"] = DownloadCategory.Programs,
        [".msi"] = DownloadCategory.Programs,
        [".msix"] = DownloadCategory.Programs,
        [".apk"] = DownloadCategory.Programs,
        [".appx"] = DownloadCategory.Programs,
        [".bat"] = DownloadCategory.Programs,
        [".ps1"] = DownloadCategory.Programs,
        [".dmg"] = DownloadCategory.Programs,
        [".deb"] = DownloadCategory.Programs,
        [".rpm"] = DownloadCategory.Programs,

        // Video
        [".mp4"] = DownloadCategory.Video,
        [".mkv"] = DownloadCategory.Video,
        [".avi"] = DownloadCategory.Video,
        [".webm"] = DownloadCategory.Video,
        [".mov"] = DownloadCategory.Video,
        [".flv"] = DownloadCategory.Video,
        [".wmv"] = DownloadCategory.Video,
        [".m4v"] = DownloadCategory.Video,
        [".m3u8"] = DownloadCategory.Video,
        [".ts"] = DownloadCategory.Video
    };

    private static readonly Dictionary<string, string> MimeExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/zip"] = ".zip",
        ["application/x-zip-compressed"] = ".zip",
        ["application/x-rar-compressed"] = ".rar",
        ["application/vnd.rar"] = ".rar",
        ["application/x-7z-compressed"] = ".7z",
        ["application/gzip"] = ".gz",
        ["application/x-tar"] = ".tar",
        ["application/pdf"] = ".pdf",
        ["application/msword"] = ".doc",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/vnd.ms-excel"] = ".xls",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["application/vnd.ms-powerpoint"] = ".ppt",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
        ["application/vnd.android.package-archive"] = ".apk",
        ["application/x-msdownload"] = ".exe",
        ["application/octet-stream"] = ".bin",
        ["video/mp4"] = ".mp4",
        ["video/x-matroska"] = ".mkv",
        ["video/webm"] = ".webm",
        ["video/quicktime"] = ".mov",
        ["video/x-msvideo"] = ".avi",
        ["application/vnd.apple.mpegurl"] = ".m3u8",
        ["application/x-mpegurl"] = ".m3u8",
        ["audio/mpeg"] = ".mp3",
        ["audio/flac"] = ".flac",
        ["audio/wav"] = ".wav",
        ["audio/aac"] = ".aac",
        ["audio/ogg"] = ".ogg",
        ["image/jpeg"] = ".jpg",
        ["image/png"] = ".png",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif",
        ["text/plain"] = ".txt",
        ["text/html"] = ".html",
        ["application/json"] = ".json"
    };

    public static DownloadCategory Classify(string fileName, string? contentType = null)
    {
        var ext = Path.GetExtension(fileName);
        if (!string.IsNullOrWhiteSpace(ext) && ExtensionMap.TryGetValue(ext, out var cat))
            return cat;

        if (!string.IsNullOrWhiteSpace(contentType))
        {
            var mime = contentType.Split(';')[0].Trim();
            if (mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                mime.Equals("application/vnd.apple.mpegurl", StringComparison.OrdinalIgnoreCase) ||
                mime.Equals("application/x-mpegurl", StringComparison.OrdinalIgnoreCase))
                return DownloadCategory.Video;
            if (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                return DownloadCategory.Music;
            if (MimeExtensionMap.TryGetValue(mime, out var mappedExt) &&
                ExtensionMap.TryGetValue(mappedExt, out var mappedCat))
                return mappedCat;
        }

        return DownloadCategory.Other;
    }

    public static string? GetExtensionForMime(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return null;
        var mime = contentType.Split(';')[0].Trim();
        return MimeExtensionMap.TryGetValue(mime, out var ext) ? ext : null;
    }

    public static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "download.bin";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        cleaned = cleaned.Trim('.', ' ');
        return string.IsNullOrWhiteSpace(cleaned) ? "download.bin" : cleaned;
    }

    public static string ResolveUniquePath(string directory, string fileName, DuplicateFileRule rule)
    {
        Directory.CreateDirectory(directory);
        var sanitized = SanitizeFileName(fileName);
        var candidate = Path.Combine(directory, sanitized);

        if (rule == DuplicateFileRule.Overwrite || !File.Exists(candidate))
            return candidate;

        var baseName = Path.GetFileNameWithoutExtension(sanitized);
        var ext = Path.GetExtension(sanitized);
        for (int i = 1; i < 10000; i++)
        {
            var next = Path.Combine(directory, $"{baseName} ({i}){ext}");
            if (!File.Exists(next))
                return next;
        }

        return Path.Combine(directory, $"{baseName}_{Guid.NewGuid():N}{ext}");
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "Bilinmiyor";
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return idx <= 1 ? $"{value:0.#} {units[idx]}" : $"{value:0.##} {units[idx]}";
    }

    public static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec <= 0) return "0 KB/s";
        if (bytesPerSec < 1024) return $"{bytesPerSec:0} B/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024:0.#} KB/s";
        return $"{bytesPerSec / (1024 * 1024):0.##} MB/s";
    }

    public static string FormatEta(double? seconds)
    {
        if (seconds is null || double.IsNaN(seconds.Value) || double.IsInfinity(seconds.Value) || seconds.Value < 0)
            return "--";
        var ts = TimeSpan.FromSeconds(Math.Min(seconds.Value, 359999));
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}sa {ts.Minutes:D2}dk {ts.Seconds:D2}sn";
        if (ts.TotalMinutes >= 1)
            return $"{ts.Minutes}dk {ts.Seconds:D2}sn";
        return $"{ts.Seconds}sn";
    }
}
