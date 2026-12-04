using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TurboDM.App.Services;
using TurboDM.App.ViewModels;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class DownloadProgressWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly DownloadItem _item;
    private readonly ObservableCollection<SegmentRowViewModel> _segmentRows = [];
    private readonly DispatcherTimer _uiTimer;

    public DownloadProgressWindow(DownloadManager manager, DownloadItem item)
    {
        InitializeComponent();
        _manager = manager;
        _item = item;

        SegmentsGrid.ItemsSource = _segmentRows;

        EnableSpeedLimitCheck.IsChecked = item.SpeedLimitBytesPerSec > 0;
        SpeedLimitBox.Text = item.SpeedLimitBytesPerSec > 0 ? (item.SpeedLimitBytesPerSec / 1024).ToString() : "1024";
        AutoCloseCheck.IsChecked = _manager.Settings.AutoCloseProgressDialog;

        CompletionActionCombo.ItemsSource = new[]
        {
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.None, "Hiçbir şey yapma"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.OpenFile, "Dosyayı aç"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.OpenFolder, "Klasörü aç"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.ExitApp, "TurboDM'den çık"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.SleepSystem, "Bilgisayarı uyku moduna al"),
            new KeyValuePair<PostCompletionAction, string>(PostCompletionAction.ShutdownSystem, "Bilgisayarı kapat")
        };
        CompletionActionCombo.DisplayMemberPath = "Value";
        CompletionActionCombo.SelectedValuePath = "Key";
        CompletionActionCombo.SelectedValue = _item.CompletionAction;

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _uiTimer.Tick += (_, _) => RefreshUi();
        Loaded += (_, _) =>
        {
            RefreshUi();
            _uiTimer.Start();
        };
        Closed += (_, _) => _uiTimer.Stop();
    }

    public string ItemId => _item.Id;

    private void RefreshUi()
    {
        Title = $"{_item.ProgressPercent:0.#}% - {_item.FileName} - TurboDM";
        HeaderFileNameText.Text = _item.FileName;
        HeaderUrlText.Text = _item.EffectiveUrl;
        HeaderPercentText.Text = $"{_item.ProgressPercent:0.#}%";

        StatusValueText.Text = _item.Status == DownloadStatus.Error && !string.IsNullOrWhiteSpace(_item.ErrorMessage)
            ? $"{LocalizationService.StatusName(_item.Status)}: {_item.ErrorMessage}"
            : LocalizationService.StatusName(_item.Status);
        ResumableValueText.Text = _item.IsResumable ? "Evet" : "Hayır";
        TotalSizeValueText.Text = _item.TotalBytes >= 0 ? CategoryClassifier.FormatBytes(_item.TotalBytes) : "Bilinmiyor";
        DownloadedValueText.Text = _item.IsHlsStream && _item.HlsTotalSegments > 0
            ? $"{CategoryClassifier.FormatBytes(_item.DownloadedBytes)} ({_item.HlsCompletedSegments}/{_item.HlsTotalSegments} parça)"
            : CategoryClassifier.FormatBytes(_item.DownloadedBytes);

        SpeedValueText.Text = _item.Status == DownloadStatus.Downloading
            ? CategoryClassifier.FormatSpeed(_item.SpeedBytesPerSec)
            : "0 KB/s";
        EtaValueText.Text = _item.Status == DownloadStatus.Downloading
            ? CategoryClassifier.FormatEta(_item.EtaSeconds)
            : "--";

        var segSnapshot = _item.Segments.ToList();
        SegmentMapBar.UpdateState(segSnapshot, _item.TotalBytes, _item.IsHlsStream);

        // Sync connection rows (cap visual rows for HLS with hundreds of segments to active + latest)
        var displaySegs = _item.IsHlsStream && segSnapshot.Count > 32
            ? segSnapshot.Where(s => s.Status == SegmentStatus.Downloading).Concat(segSnapshot.TakeLast(16)).Distinct().ToList()
            : segSnapshot;

        if (_segmentRows.Count != displaySegs.Count ||
            (_segmentRows.Count > 0 && _segmentRows[0].Model != displaySegs[0]))
        {
            _segmentRows.Clear();
            foreach (var s in displaySegs)
                _segmentRows.Add(new SegmentRowViewModel(s));
        }
        else
        {
            foreach (var row in _segmentRows)
                row.Refresh();
        }

        bool isRunning = _item.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging;
        PauseResumeBtn.Content = isRunning ? "Durdur" : "Devam Et";
        PauseResumeBtn.IsEnabled = _item.Status != DownloadStatus.Completed;

        if (_item.Status == DownloadStatus.Completed)
        {
            OpenFolderBtn.Visibility = Visibility.Visible;
            OpenFileBtn.Visibility = Visibility.Visible;
            _uiTimer.Stop();

            if (AutoCloseCheck.IsChecked == true)
                Close();
        }
    }

    private void PauseResumeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_item.Status is DownloadStatus.Downloading or DownloadStatus.Probing)
            _manager.PauseDownload(_item.Id);
        else
            _manager.StartDownload(_item.Id);
        RefreshUi();
    }

    private void ApplySpeedLimit_Click(object sender, RoutedEventArgs e)
    {
        if (EnableSpeedLimitCheck.IsChecked != true)
        {
            _manager.SetItemSpeedLimit(_item.Id, 0);
            return;
        }

        if (long.TryParse(SpeedLimitBox.Text.Trim(), out long kbps) && kbps > 0)
            _manager.SetItemSpeedLimit(_item.Id, kbps * 1024);
    }

    private void CompletionActionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _item is null) return;
        if (CompletionActionCombo.SelectedValue is PostCompletionAction action)
        {
            _item.CompletionAction = action;
            _manager.SaveDownloads();
        }
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e) =>
        SystemPowerService.OpenContainingFolder(_item.DestinationPath);

    private void OpenFileBtn_Click(object sender, RoutedEventArgs e) =>
        SystemPowerService.OpenFile(_item.DestinationPath);

    private void HideBtn_Click(object sender, RoutedEventArgs e) => Close();
}
