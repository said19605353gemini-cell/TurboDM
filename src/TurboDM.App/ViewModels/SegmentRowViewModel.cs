using System.ComponentModel;
using System.Runtime.CompilerServices;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.ViewModels;

public sealed class SegmentRowViewModel : INotifyPropertyChanged
{
    public SegmentInfo Model { get; }

    public SegmentRowViewModel(SegmentInfo model)
    {
        Model = model;
    }

    public int No => Model.Index + 1;
    public string DownloadedText => CategoryClassifier.FormatBytes(Model.DownloadedBytes);
    public string TotalText => Model.TotalLength >= 0 ? CategoryClassifier.FormatBytes(Model.TotalLength) : "--";
    public string StatusText => LocalizationService.SegmentStatusName(Model.Status);
    public string SpeedText => Model.Status == SegmentStatus.Downloading
        ? CategoryClassifier.FormatSpeed(Model.SpeedBytesPerSec)
        : "--";
    public string ProgressText => Model.TotalLength > 0 ? $"{Model.ProgressPercent:0.#}%" : "--";

    public void Refresh()
    {
        OnPropertyChanged(nameof(DownloadedText));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(ProgressText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
