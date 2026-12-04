using System.Text.Json.Serialization;

namespace TurboDM.Core.Models;

public sealed class SegmentInfo
{
    public int Index { get; set; }
    public long StartByte { get; set; }

    /// <summary>
    /// Inclusive end byte. -1 indicates an open-ended single-stream download.
    /// </summary>
    public long EndByte { get; set; }

    private long _downloadedBytes;
    public long DownloadedBytes
    {
        get => Interlocked.Read(ref _downloadedBytes);
        set => Interlocked.Exchange(ref _downloadedBytes, value);
    }

    public SegmentStatus Status { get; set; } = SegmentStatus.Pending;

    [JsonIgnore]
    public double SpeedBytesPerSec { get; set; }

    [JsonIgnore]
    public string? LastError { get; set; }

    [JsonIgnore]
    public long TotalLength => EndByte >= StartByte ? (EndByte - StartByte + 1) : -1;

    [JsonIgnore]
    public long CurrentOffset => StartByte + DownloadedBytes;

    [JsonIgnore]
    public long RemainingBytes => EndByte >= StartByte ? Math.Max(0, TotalLength - DownloadedBytes) : long.MaxValue;

    [JsonIgnore]
    public double ProgressPercent => TotalLength > 0
        ? Math.Clamp((double)DownloadedBytes / TotalLength * 100.0, 0, 100)
        : 0;

    public long AddDownloaded(long delta) => Interlocked.Add(ref _downloadedBytes, delta);
}
