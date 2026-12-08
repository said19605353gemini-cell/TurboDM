using System.Text.Json.Serialization;

namespace TurboDM.Core.Models;

public sealed class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Url { get; set; } = string.Empty;
    public string? FinalUrl { get; set; }
    public string FileName { get; set; } = "download.bin";
    public string SaveDirectory { get; set; } = string.Empty;
    public string TempPartPath { get; set; } = string.Empty;
    public DownloadCategory Category { get; set; } = DownloadCategory.Other;

    public long TotalBytes { get; set; } = -1;
    public long DownloadedBytes { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public bool IsResumable { get; set; }
    public int MaxConnections { get; set; } = 8;
    public long SpeedLimitBytesPerSec { get; set; } // 0 = unlimited

    public string? Referer { get; set; }
    public string? UserAgent { get; set; }
    public string? CookieHeader { get; set; }
    public Dictionary<string, string> CustomHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string QueueId { get; set; } = "main";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }
    public PostCompletionAction CompletionAction { get; set; } = PostCompletionAction.None;

    public string? ContentType { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? ErrorMessage { get; set; }
    public string? Description { get; set; }

    public string? Sha256 { get; set; }
    public string? Md5 { get; set; }

    // HLS streaming metadata
    public bool IsHlsStream { get; set; }
    public int HlsTotalSegments { get; set; }
    public int HlsCompletedSegments { get; set; }

    // Video site (YouTube, etc.) metadata
    public bool IsVideoPage { get; set; }
    public string? SelectedFormatSelector { get; set; }
    public bool AudioOnly { get; set; }

    public List<SegmentInfo> Segments { get; set; } = [];

    [JsonIgnore]
    public double SpeedBytesPerSec { get; set; }

    [JsonIgnore]
    public string? TransientStatusDetail { get; set; }

    [JsonIgnore]
    public string? LastDumpPath { get; set; }

    public event Action<int>? MaxConnectionsChanged;

    internal void NotifyMaxConnectionsChanged() => MaxConnectionsChanged?.Invoke(MaxConnections);

    [JsonIgnore]
    private readonly List<string> _diagnosticLog = [];

    [JsonIgnore]
    private readonly Lock _diagnosticLock = new();

    public void AppendDiagnostic(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
            return;

        lock (_diagnosticLock)
        {
            if (_diagnosticLog.Count >= 300)
                _diagnosticLog.RemoveAt(0);
            _diagnosticLog.Add(entry);
        }
    }

    public List<string> GetDiagnosticSnapshot()
    {
        lock (_diagnosticLock)
        {
            return [.. _diagnosticLog];
        }
    }

    [JsonIgnore]
    public double? EtaSeconds => SpeedBytesPerSec > 1 && TotalBytes > 0 && DownloadedBytes < TotalBytes
        ? (TotalBytes - DownloadedBytes) / SpeedBytesPerSec
        : null;

    [JsonIgnore]
    public double ProgressPercent
    {
        get
        {
            if (Status == DownloadStatus.Completed)
                return 100.0;
            if (IsHlsStream && HlsTotalSegments > 0)
                return Math.Clamp((double)HlsCompletedSegments / HlsTotalSegments * 100.0, 0, 100);
            if (TotalBytes > 0)
                return Math.Clamp((double)DownloadedBytes / TotalBytes * 100.0, 0, 100);
            return 0.0;
        }
    }

    [JsonIgnore]
    public string DestinationPath => Path.Combine(SaveDirectory, FileName);

    public string EffectiveUrl => string.IsNullOrWhiteSpace(FinalUrl) ? Url : FinalUrl;
}
