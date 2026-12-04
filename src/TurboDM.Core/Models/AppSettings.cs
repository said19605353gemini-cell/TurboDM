namespace TurboDM.Core.Models;

public sealed class AppSettings
{
    public AppLanguage Language { get; set; } = AppLanguage.Turkish;
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    public string DefaultSaveDirectory { get; set; } = GetDefaultDownloadsFolder();
    public string TempDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TurboDM", "Temp");

    public Dictionary<DownloadCategory, string> CategoryDirectories { get; set; } = CreateDefaultCategoryDirs();

    public int MaxConnectionsPerDownload { get; set; } = 8;
    public long GlobalSpeedLimitKBps { get; set; } = 0; // 0 = unlimited
    public int ConnectTimeoutSeconds { get; set; } = 25;
    public int MaxRetries { get; set; } = 5;

    public bool ClipboardMonitorEnabled { get; set; } = true;
    public List<string> MonitoredExtensions { get; set; } =
    [
        ".zip", ".rar", ".7z", ".tar", ".gz", ".xz", ".iso", ".cab",
        ".exe", ".msi", ".msix", ".apk", ".dmg", ".bin",
        ".mp4", ".mkv", ".avi", ".webm", ".mov", ".flv", ".wmv", ".m3u8", ".ts",
        ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".epub"
    ];

    public bool ShowProgressDialog { get; set; } = true;
    public bool AutoCloseProgressDialog { get; set; } = false;
    public bool PlaySoundOnComplete { get; set; } = true;
    public bool ShowDropBasket { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;

    public bool BrowserBridgeEnabled { get; set; } = true;
    public int BrowserBridgePort { get; set; } = 49271;

    public DuplicateFileRule DuplicateRule { get; set; } = DuplicateFileRule.AutoRename;

    public ProxyMode ProxyMode { get; set; } = ProxyMode.System;
    public string? ProxyHost { get; set; }
    public int ProxyPort { get; set; } = 8080;
    public string? ProxyUsername { get; set; }
    public string? ProxyPassword { get; set; }

    public string CustomUserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";

    public bool UseCategorySubfolders { get; set; } = true;

    public string? CustomYtDlpPath { get; set; }
    public string? CustomFfmpegPath { get; set; }

    public string GetTargetDirectory(DownloadCategory category)
    {
        if (UseCategorySubfolders && CategoryDirectories.TryGetValue(category, out var catDir) && !string.IsNullOrWhiteSpace(catDir))
            return catDir;
        return DefaultSaveDirectory;
    }

    public static string GetDefaultDownloadsFolder()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(userProfile, "Downloads");
        return Directory.Exists(downloads) ? downloads : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TurboDM");
    }

    public static Dictionary<DownloadCategory, string> CreateDefaultCategoryDirs()
    {
        var root = GetDefaultDownloadsFolder();
        return new Dictionary<DownloadCategory, string>
        {
            [DownloadCategory.Compressed] = Path.Combine(root, "Compressed"),
            [DownloadCategory.Documents] = Path.Combine(root, "Documents"),
            [DownloadCategory.Music] = Path.Combine(root, "Music"),
            [DownloadCategory.Programs] = Path.Combine(root, "Programs"),
            [DownloadCategory.Video] = Path.Combine(root, "Video"),
            [DownloadCategory.Other] = root
        };
    }
}
