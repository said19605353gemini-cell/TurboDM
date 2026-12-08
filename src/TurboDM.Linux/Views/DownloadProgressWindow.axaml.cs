using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TurboDM.Core.Models;
using TurboDM.Core.Services;
using TurboDM.Linux.Services;
using TurboDM.Linux.ViewModels;

namespace TurboDM.Linux.Views;

public sealed record ActionOption(PostCompletionAction Action, string Label);

public partial class DownloadProgressWindow : Window
{
    private static readonly int[] ConnectionPresets = [1, 2, 4, 8, 12, 16, 24, 32];

    private readonly DownloadManager _manager;
    private readonly DownloadItem _item;
    private readonly ObservableCollection<SegmentRowViewModel> _segmentRows = [];
    private readonly DispatcherTimer _uiTimer;
    private bool _syncingConnCombo;
    private int _lastLoggedTraceCount = -1;
    private DownloadStatus? _lastLoggedStatus;

    public DownloadProgressWindow()
    {
        InitializeComponent();
        _manager = null!;
        _item = null!;
        _uiTimer = new DispatcherTimer();
    }

    public DownloadProgressWindow(DownloadManager manager, DownloadItem item)
    {
        InitializeComponent();
        _manager = manager;
        _item = item;
        SegmentsList.ItemsSource = _segmentRows;

        var choices = ConnectionPresets.Contains(item.MaxConnections)
            ? ConnectionPresets.ToList()
            : ConnectionPresets.Append(item.MaxConnections).OrderBy(x => x).ToList();
        ConnectionsCombo.ItemsSource = choices;
        _syncingConnCombo = true;
        ConnectionsCombo.SelectedItem = item.MaxConnections;
        _syncingConnCombo = false;

        EnableSpeedLimitCheck.IsChecked = item.SpeedLimitBytesPerSec > 0;
        SpeedLimitBox.Text = item.SpeedLimitBytesPerSec > 0 ? (item.SpeedLimitBytesPerSec / 1024).ToString() : "1024";
        AutoCloseCheck.IsChecked = _manager.Settings.AutoCloseProgressDialog;

        var actions = new List<ActionOption>
        {
            new(PostCompletionAction.None, "Hiçbir şey yapma"),
            new(PostCompletionAction.OpenFile, "Dosyayı aç"),
            new(PostCompletionAction.OpenFolder, "Klasörü aç"),
            new(PostCompletionAction.ExitApp, "TurboDM'den çık"),
            new(PostCompletionAction.SleepSystem, "Bilgisayarı uyku moduna al"),
            new(PostCompletionAction.ShutdownSystem, "Bilgisayarı kapat")
        };
        CompletionActionCombo.ItemsSource = actions;
        CompletionActionCombo.SelectedItem = actions.FirstOrDefault(a => a.Action == item.CompletionAction) ?? actions[0];

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _uiTimer.Tick += (_, _) => RefreshUi();
        Opened += (_, _) =>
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
            : (!string.IsNullOrWhiteSpace(_item.TransientStatusDetail) && _item.Status is DownloadStatus.Probing or DownloadStatus.Merging or DownloadStatus.Downloading
                ? _item.TransientStatusDetail
                : LocalizationService.StatusName(_item.Status));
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

        bool hasErr = _item.Status == DownloadStatus.Error && !string.IsNullOrWhiteSpace(_item.ErrorMessage);
        ErrorBanner.IsVisible = hasErr;
        if (hasErr)
            ErrorBannerText.Text = _item.ErrorMessage!;

        int traceCount = _item.GetDiagnosticSnapshot().Count;
        if (_lastLoggedTraceCount != traceCount || _lastLoggedStatus != _item.Status)
        {
            _lastLoggedTraceCount = traceCount;
            _lastLoggedStatus = _item.Status;
            RefreshDiagnosticView();
        }

        var segSnapshot = _item.Segments.ToList();
        SegmentMapBar.UpdateState(segSnapshot, _item.TotalBytes, _item.IsHlsStream);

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
        bool isCompleted = _item.Status == DownloadStatus.Completed;

        StartBtn.IsEnabled = !isRunning && !isCompleted;
        StopBtn.IsEnabled = isRunning;

        bool canEditConnections = !isCompleted && (_item.IsResumable || _item.IsHlsStream || _item.IsVideoPage || !isRunning || _item.Segments.Count == 0);
        ConnectionsCombo.IsEnabled = canEditConnections;
        DecreaseConnBtn.IsEnabled = canEditConnections && _item.MaxConnections > 1;
        IncreaseConnBtn.IsEnabled = canEditConnections && _item.MaxConnections < 32;

        if (!ConnectionsCombo.IsDropDownOpen &&
            (ConnectionsCombo.SelectedItem is not int selConn || selConn != _item.MaxConnections))
        {
            _syncingConnCombo = true;
            if (ConnectionsCombo.ItemsSource is List<int> list && !list.Contains(_item.MaxConnections))
            {
                list.Add(_item.MaxConnections);
                list.Sort();
                ConnectionsCombo.ItemsSource = null;
                ConnectionsCombo.ItemsSource = list;
            }
            ConnectionsCombo.SelectedItem = _item.MaxConnections;
            _syncingConnCombo = false;
        }

        if (isCompleted)
            ConnHintText.Text = "İndirme tamamlandı";
        else if (!canEditConnections)
            ConnHintText.Text = "Bu sunucu tek bağlantıyı destekliyor";
        else if (isRunning && _item.IsVideoPage)
            ConnHintText.Text = "Değişiklik sonraki video/devamda uygulanır";
        else if (isRunning)
            ConnHintText.Text = "İndirme sırasında da artırıp azaltabilirsiniz";
        else
            ConnHintText.Text = "Yeni bağlantı sayısını seçip Başlat'a basın";

        int activeCount = segSnapshot.Count(s => s.Status is SegmentStatus.Downloading or SegmentStatus.Connecting);
        ActiveConnBadge.Text = isRunning ? $"{activeCount} / {_item.MaxConnections} aktif" : $"{_item.MaxConnections} bağlantı";

        if (isCompleted)
        {
            OpenFolderBtn.IsVisible = true;
            OpenFileBtn.IsVisible = true;
            if (AutoCloseCheck.IsChecked == true)
                Close();
        }
    }

    private void StartBtn_Click(object? sender, RoutedEventArgs e)
    {
        _manager.StartDownload(_item.Id);
        RefreshUi();
    }

    private void StopBtn_Click(object? sender, RoutedEventArgs e)
    {
        _manager.PauseDownload(_item.Id);
        RefreshUi();
    }

    private void DecreaseConnBtn_Click(object? sender, RoutedEventArgs e) =>
        SetConnections(_item.MaxConnections - 1);

    private void IncreaseConnBtn_Click(object? sender, RoutedEventArgs e) =>
        SetConnections(_item.MaxConnections + 1);

    private void ConnectionsCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _syncingConnCombo) return;
        if (ConnectionsCombo.SelectedItem is int count)
            SetConnections(count);
    }

    private void SetConnections(int value)
    {
        int clamped = Math.Clamp(value, 1, 32);
        if (!_manager.UpdateItemMaxConnections(_item.Id, clamped))
            return;

        if (ConnectionsCombo.ItemsSource is List<int> list && !list.Contains(clamped))
        {
            list.Add(clamped);
            list.Sort();
            ConnectionsCombo.ItemsSource = null;
            ConnectionsCombo.ItemsSource = list;
        }
        _syncingConnCombo = true;
        ConnectionsCombo.SelectedItem = clamped;
        _syncingConnCombo = false;
        RefreshUi();
    }

    private void ApplySpeedLimit_Click(object? sender, RoutedEventArgs e)
    {
        if (EnableSpeedLimitCheck.IsChecked != true)
        {
            _manager.SetItemSpeedLimit(_item.Id, 0);
            return;
        }
        if (long.TryParse(SpeedLimitBox.Text?.Trim(), out long kbps) && kbps > 0)
            _manager.SetItemSpeedLimit(_item.Id, kbps * 1024);
    }

    private void CompletionActionCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _item is null) return;
        if (CompletionActionCombo.SelectedItem is ActionOption opt)
        {
            _item.CompletionAction = opt.Action;
            _manager.SaveDownloads();
        }
    }

    private void OpenFolderBtn_Click(object? sender, RoutedEventArgs e) =>
        LinuxDesktopService.OpenContainingFolder(_item.DestinationPath);

    private void OpenFileBtn_Click(object? sender, RoutedEventArgs e) =>
        LinuxDesktopService.OpenFile(_item.DestinationPath);

    private void RefreshDiagnosticView()
    {
        if (DiagnosticLogBox is null) return;
        DiagnosticLogBox.Text = DiagnosticLogger.BuildItemDumpText(_item, _manager.Settings);
        DumpPathText.Text = !string.IsNullOrWhiteSpace(_item.LastDumpPath)
            ? $"Hata Dökümü: {_item.LastDumpPath}"
            : $"Günlük Log: {DiagnosticLogger.CurrentLogFilePath}";
    }

    private void OpenDiagnosticTab_Click(object? sender, RoutedEventArgs e)
    {
        RefreshDiagnosticView();
        ProgressTabs.SelectedItem = DiagnosticTab;
    }

    private async void CopyLogBtn_Click(object? sender, RoutedEventArgs e)
    {
        var dump = DiagnosticLogger.BuildItemDumpText(_item, _manager.Settings);
        if (Clipboard is not null)
        {
            try
            {
                await Clipboard.SetTextAsync(dump);
                CopyLogBtn.Content = "Kopyalandı ✓";
            }
            catch { }
        }
    }

    private void SaveDumpBtn_Click(object? sender, RoutedEventArgs e)
    {
        var path = DiagnosticLogger.WriteFailureDump(_item, _manager.Settings, reason: "UserManualDump");
        RefreshDiagnosticView();
        if (!string.IsNullOrWhiteSpace(path))
            LinuxDesktopService.OpenContainingFolder(path);
    }

    private void OpenLogsDirBtn_Click(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(DiagnosticLogger.LogsDirectory);
        LinuxDesktopService.OpenFolder(DiagnosticLogger.LogsDirectory);
    }

    private void HideBtn_Click(object? sender, RoutedEventArgs e) => Close();
}
