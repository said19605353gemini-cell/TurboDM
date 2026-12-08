using System.ComponentModel;
using System.Runtime.CompilerServices;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.ViewModels;

public sealed class DownloadRowViewModel : INotifyPropertyChanged
{
    public DownloadItem Model { get; }

    public DownloadRowViewModel(DownloadItem model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string FileName => Model.FileName;
    public string Url => Model.EffectiveUrl;
    public DownloadCategory Category => Model.Category;
    public DownloadStatus Status => Model.Status;
    public string CategoryName => LocalizationService.CategoryName(Model.Category);
    public string CategoryBadge => Model.Category switch
    {
        DownloadCategory.Compressed => "ZIP",
        DownloadCategory.Documents => "DOC",
        DownloadCategory.Music => "MP3",
        DownloadCategory.Programs => "APP",
        DownloadCategory.Video => Model.IsHlsStream ? "HLS" : "VID",
        _ => "FILE"
    };

    public string SizeText => Model.TotalBytes >= 0
        ? CategoryClassifier.FormatBytes(Model.TotalBytes)
        : (Model.DownloadedBytes > 0 ? CategoryClassifier.FormatBytes(Model.DownloadedBytes) : LocalizationService.Get("Unknown"));

    public string StatusText => Model.Status == DownloadStatus.Error && !string.IsNullOrWhiteSpace(Model.ErrorMessage)
        ? $"{LocalizationService.StatusName(Model.Status)}: {Model.ErrorMessage}"
        : (!string.IsNullOrWhiteSpace(Model.TransientStatusDetail) && Model.Status is DownloadStatus.Probing or DownloadStatus.Merging or DownloadStatus.Downloading
            ? Model.TransientStatusDetail
            : LocalizationService.StatusName(Model.Status));

    public double ProgressPercent => Model.ProgressPercent;

    public string ProgressText => Model.IsHlsStream && Model.HlsTotalSegments > 0
        ? $"{Model.ProgressPercent:0.#}% ({Model.HlsCompletedSegments}/{Model.HlsTotalSegments})"
        : $"{Model.ProgressPercent:0.#}%";

    public string SpeedText => Model.Status == DownloadStatus.Downloading
        ? CategoryClassifier.FormatSpeed(Model.SpeedBytesPerSec)
        : "--";

    public string EtaText => Model.Status == DownloadStatus.Downloading
        ? CategoryClassifier.FormatEta(Model.EtaSeconds)
        : "--";

    public string ConnectionsText => Model.IsHlsStream
        ? $"{Model.MaxConnections} (HLS)"
        : (Model.Status is DownloadStatus.Downloading or DownloadStatus.Probing
            ? $"{Model.Segments.Count(s => s.Status == SegmentStatus.Downloading)}/{Math.Max(Model.MaxConnections, Model.Segments.Count)}"
            : (Model.Status is DownloadStatus.Paused or DownloadStatus.Queued or DownloadStatus.Error
                ? $"0/{Model.MaxConnections}"
                : $"0/{Math.Max(1, Model.Segments.Count)}"));

    public string AddedDateText => Model.CreatedAt.ToString("dd.MM.yyyy HH:mm");
    public string Description => Model.Description ?? string.Empty;

    public string StatusColorHex => Model.Status switch
    {
        DownloadStatus.Completed => "#10B981",
        DownloadStatus.Downloading => "#0EA5E9",
        DownloadStatus.Merging or DownloadStatus.Probing => "#38BDF8",
        DownloadStatus.Paused => "#F59E0B",
        DownloadStatus.Error => "#EF4444",
        _ => "#64748B"
    };

    public void Refresh()
    {
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(CategoryName));
        OnPropertyChanged(nameof(CategoryBadge));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColorHex));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
        OnPropertyChanged(nameof(ConnectionsText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
