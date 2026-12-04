namespace TurboDM.Core.Models;

public sealed class UrlProbeResult
{
    public bool Success { get; set; }
    public string RequestedUrl { get; set; } = string.Empty;
    public string FinalUrl { get; set; } = string.Empty;
    public string FileName { get; set; } = "download.bin";
    public long TotalBytes { get; set; } = -1;
    public bool IsResumable { get; set; }
    public string? ContentType { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public bool IsHlsPlaylist { get; set; }
    public List<HlsVariantInfo> HlsVariants { get; set; } = [];
    public bool IsVideoPage { get; set; }
    public string? VideoTitle { get; set; }
    public List<VideoFormatInfo> VideoFormats { get; set; } = [];
    public bool VideoToolsMissing { get; set; }
    public string? ErrorMessage { get; set; }
    public int HttpStatusCode { get; set; }
}

public sealed class VideoFormatInfo
{
    public string FormatSelector { get; set; } = string.Empty;
    public string DirectUrl { get; set; } = string.Empty;
    public string Extension { get; set; } = "mp4";
    public string Resolution { get; set; } = string.Empty;
    public int? Height { get; set; }
    public long EstimatedBytes { get; set; } = -1;
    public bool IsAudioOnly { get; set; }
    public bool RequiresFfmpeg { get; set; }
    public string DisplayName { get; set; } = string.Empty;
}

public sealed class HlsVariantInfo
{
    public string Url { get; set; } = string.Empty;
    public long Bandwidth { get; set; }
    public string? Resolution { get; set; }
    public string? Codecs { get; set; }
    public string DisplayName => string.IsNullOrWhiteSpace(Resolution)
        ? $"{Bandwidth / 1000} kbps"
        : $"{Resolution} ({Bandwidth / 1000} kbps)";
}
