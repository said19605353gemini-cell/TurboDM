using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TurboDM.Core.Models;
using TurboDM.Core.Services;
using TurboDM.Linux.Services;
using TurboDM.Linux.ViewModels;

namespace TurboDM.Linux.Views;

public partial class MainWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly BrowserBridgeServer _bridge;

    private readonly ObservableCollection<DownloadRowViewModel> _visibleRows = [];
    private readonly Dictionary<string, DownloadRowViewModel> _rowLookup = new();
    private readonly Dictionary<string, DownloadProgressWindow> _progressWindows = new();

    private string _currentFilterTag = "ALL";
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _clipboardTimer;
    private string? _lastClipboardSeen;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        _manager = null!;
        _bridge = null!;
        _refreshTimer = new DispatcherTimer();
        _clipboardTimer = new DispatcherTimer();
    }

    public MainWindow(DownloadManager manager, BrowserBridgeServer bridge)
    {
        InitializeComponent();
        _manager = manager;
        _bridge = bridge;

        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://TurboDM/Assets/turbodm.png"));
            Icon = new WindowIcon(iconStream);
        }
        catch { }

        DownloadsList.ItemsSource = _visibleRows;
        DownloadsList.AddHandler(PointerPressedEvent, OnDownloadsListPointerPressed, RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        _manager.DownloadAdded += item => Dispatcher.UIThread.Post(() => OnDownloadAdded(item));
        _manager.DownloadUpdated += item => Dispatcher.UIThread.Post(() => OnDownloadUpdated(item));
        _manager.DownloadRemoved += item => Dispatcher.UIThread.Post(() => OnDownloadRemoved(item));
        _manager.DownloadCompleted += item => Dispatcher.UIThread.Post(() => OnDownloadCompleted(item));
        _manager.CompletionActionRequested += (act, target) =>
            Dispatcher.UIThread.Post(() => LinuxDesktopService.ExecutePostCompletion(act, target));
        _manager.ExternalDownloadRequested += req => Dispatcher.UIThread.Post(() => OnExternalDownloadRequested(req));
        _manager.ExternalGrabRequested += req => Dispatcher.UIThread.Post(() => OnExternalGrabRequested(req));

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _refreshTimer.Tick += (_, _) => PeriodicRefresh();

        _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _clipboardTimer.Tick += async (_, _) => await CheckClipboardAsync();

        Opened += (_, _) =>
        {
            RebuildRows();
            RefreshQueuesSidebar();
            UpdateStatusBar();
            ApplyLocalizedLabels();
            _refreshTimer.Start();
            _clipboardTimer.Start();
        };

        Closing += MainWindow_Closing;
    }

    public void PrepareForForceExit()
    {
        _allowClose = true;
        _refreshTimer.Stop();
        _clipboardTimer.Stop();
        foreach (var w in _progressWindows.Values.ToList())
            w.Close();
    }

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    public void ToggleClipboardFromTray() => ToggleClipboardStatus_Click(this, new RoutedEventArgs());

    private void MainWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (!_allowClose && _manager.Settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private async Task CheckClipboardAsync()
    {
        if (!_manager.Settings.ClipboardMonitorEnabled || Clipboard is null)
            return;

        try
        {
            var text = (await Clipboard.TryGetTextAsync())?.Trim();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 2048 || text.Contains('\n'))
                return;

            if (string.Equals(_lastClipboardSeen, text, StringComparison.Ordinal))
                return;

            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return;

            var ext = Path.GetExtension(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(ext) ||
                !_manager.Settings.MonitoredExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
                return;

            _lastClipboardSeen = text;
            ShowAddUrlDialog(text);
        }
        catch { }
    }

    private void PeriodicRefresh()
    {
        var (active, speed) = _manager.GetLiveStats();
        BandwidthSparkline.AddSample(speed);
        SidebarSpeedText.Text = CategoryClassifier.FormatSpeed(speed);

        foreach (var row in _visibleRows)
        {
            if (row.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging)
                row.Refresh();
        }

        UpdateStatusBar(active, speed);
    }

    private void UpdateStatusBar(int? activeOverride = null, double? speedOverride = null)
    {
        var (active, speed) = activeOverride.HasValue && speedOverride.HasValue
            ? (activeOverride.Value, speedOverride.Value)
            : _manager.GetLiveStats();

        int totalCount = _manager.GetItemsSnapshot().Count;
        var speedText = CategoryClassifier.FormatSpeed(speed);
        bool tr = _manager.Settings.Language == AppLanguage.Turkish;

        StatusCountText.Text = tr
            ? $"Toplam: {totalCount} dosya • {active} aktif"
            : $"Total: {totalCount} files • {active} active";
        StatusTotalSpeedText.Text = tr
            ? $"Toplam Hız: {speedText}"
            : $"Total Speed: {speedText}";

        GlobalCapBadge.Text = _manager.Settings.GlobalSpeedLimitKBps > 0
            ? $"Hız Sınırı: {_manager.Settings.GlobalSpeedLimitKBps} KB/s"
            : "Hız Sınırı: Sınırsız";

        bool clip = _manager.Settings.ClipboardMonitorEnabled;
        ClipboardStatusBtn.Content = tr
            ? (clip ? "Pano İzleme: Açık" : "Pano İzleme: Kapalı")
            : (clip ? "Clipboard: On" : "Clipboard: Off");

        BridgeStatusBadge.Content = tr
            ? (_bridge.IsListening ? "Tarayıcı Bağlantısı: Hazır" : "Tarayıcı Bağlantısı: Kapalı")
            : (_bridge.IsListening ? "Browser Extension: Ready" : "Browser Extension: Off");

        (Application.Current as App)?.UpdateTrayState(clip, active, speedText);
    }

    private void RebuildRows()
    {
        if (_manager is null) return;
        _visibleRows.Clear();
        _rowLookup.Clear();
        var query = SearchBox?.Text?.Trim() ?? string.Empty;

        foreach (var item in _manager.GetItemsSnapshot())
        {
            if (!MatchesFilter(item, query)) continue;
            var vm = new DownloadRowViewModel(item);
            _visibleRows.Add(vm);
            _rowLookup[item.Id] = vm;
        }
    }

    private bool MatchesFilter(DownloadItem item, string query)
    {
        if (!string.IsNullOrEmpty(query) &&
            !item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
            !item.EffectiveUrl.Contains(query, StringComparison.OrdinalIgnoreCase))
            return false;

        return _currentFilterTag switch
        {
            "ALL" => true,
            "UNFINISHED" => item.Status != DownloadStatus.Completed,
            "FINISHED" => item.Status == DownloadStatus.Completed,
            _ when _currentFilterTag.StartsWith("CAT_", StringComparison.Ordinal) =>
                Enum.TryParse<DownloadCategory>(_currentFilterTag[4..], out var cat) && item.Category == cat,
            _ when _currentFilterTag.StartsWith("QUEUE_", StringComparison.Ordinal) =>
                item.QueueId == _currentFilterTag[6..],
            _ => true
        };
    }

    private void RefreshQueuesSidebar()
    {
        QueuesNode.Items.Clear();
        MoveToQueueMenu.Items.Clear();

        foreach (var q in _manager.GetQueuesSnapshot())
        {
            QueuesNode.Items.Add(new TreeViewItem { Header = q.Name, Tag = $"QUEUE_{q.Id}" });

            var mi = new MenuItem { Header = q.Name, Tag = q.Id };
            mi.Click += (s, _) =>
            {
                if (s is MenuItem m && m.Tag is string qId)
                {
                    foreach (var row in GetSelectedRows())
                        _manager.MoveItemToQueue(row.Id, qId);
                    RebuildRows();
                }
            };
            MoveToQueueMenu.Items.Add(mi);
        }
    }

    private void OnDownloadAdded(DownloadItem item)
    {
        if (MatchesFilter(item, SearchBox?.Text?.Trim() ?? string.Empty))
        {
            var vm = new DownloadRowViewModel(item);
            _visibleRows.Insert(0, vm);
            _rowLookup[item.Id] = vm;
        }

        if (_manager.Settings.ShowProgressDialog &&
            item.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Queued)
        {
            OpenProgressWindow(item);
        }

        UpdateStatusBar();
    }

    private void OnDownloadUpdated(DownloadItem item)
    {
        if (_rowLookup.TryGetValue(item.Id, out var vm))
            vm.Refresh();
    }

    private void OnDownloadRemoved(DownloadItem item)
    {
        if (_rowLookup.Remove(item.Id, out var vm))
            _visibleRows.Remove(vm);
        if (_progressWindows.Remove(item.Id, out var win))
            win.Close();
        UpdateStatusBar();
    }

    private void OnDownloadCompleted(DownloadItem item)
    {
        if (_rowLookup.TryGetValue(item.Id, out var vm))
            vm.Refresh();

        if (_manager.Settings.PlaySoundOnComplete)
            LinuxDesktopService.PlayCompletionSound();

        UpdateStatusBar();
    }

    private async void OnExternalDownloadRequested(ExternalDownloadRequest req)
    {
        _lastClipboardSeen = req.Url;

        if (req.AutoStart)
        {
            _manager.AddDownload(
                url: req.Url,
                fileName: req.FileName,
                startImmediately: true,
                referer: req.Referer,
                userAgent: req.UserAgent,
                cookie: req.Cookie,
                customHeaders: req.Headers,
                description: req.SourceTitle,
                isVideoPage: req.IsVideoPage,
                audioOnly: req.AudioOnly);
            return;
        }

        var dlg = new AddDownloadDialog(
            _manager,
            req.Url,
            req.FileName,
            req.IsVideoPage,
            req.AudioOnly,
            req.PreferredQuality,
            suggestedTitle: req.SourceTitle,
            description: req.SourceTitle)
        {
            Referer = req.Referer,
            UserAgent = req.UserAgent,
            CookieHeader = req.Cookie,
            CustomHeaders = req.Headers
        };
        if (IsVisible && WindowState != WindowState.Minimized && IsActive)
            await dlg.ShowDialog(this);
        else
            dlg.Show();
    }

    private async void OnExternalGrabRequested(ExternalGrabRequest req)
    {
        RestoreFromTray();
        var win = new SiteGrabberWindow(_manager, req.PageUrl, req.Links);
        await win.ShowDialog(this);
    }

    public async void ShowAddUrlDialog(string? initialUrl = null)
    {
        if (string.IsNullOrWhiteSpace(initialUrl) && Clipboard is not null)
        {
            try
            {
                var clip = (await Clipboard.TryGetTextAsync())?.Trim();
                if (Uri.TryCreate(clip, UriKind.Absolute, out var u) &&
                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                    initialUrl = clip;
            }
            catch { }
        }

        var dlg = new AddDownloadDialog(_manager, initialUrl);
        if (IsVisible && WindowState != WindowState.Minimized && IsActive)
            await dlg.ShowDialog(this);
        else
            dlg.Show();
    }

    private void OpenProgressWindow(DownloadItem item)
    {
        if (_progressWindows.TryGetValue(item.Id, out var existing))
        {
            existing.Activate();
            return;
        }

        var win = new DownloadProgressWindow(_manager, item);
        win.Closed += (_, _) => _progressWindows.Remove(item.Id);
        win.Opened += async (_, _) =>
        {
            win.Topmost = true;
            win.Activate();
            await Task.Delay(180);
            win.Topmost = false;
        };
        _progressWindows[item.Id] = win;
        win.Show();
    }

    private void OnDownloadsListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(DownloadsList).Properties.IsRightButtonPressed)
            return;

        if (e.Source is Visual visual)
        {
            var listItem = visual.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (listItem?.DataContext is DownloadRowViewModel row)
            {
                if (DownloadsList.SelectedItems is not null && !DownloadsList.SelectedItems.Contains(row))
                {
                    DownloadsList.SelectedItems.Clear();
                    DownloadsList.SelectedItems.Add(row);
                }
            }
        }
    }

    private void DownloadsContextMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var selected = GetSelectedRows();
        bool hasAny = selected.Count > 0;
        var first = selected.FirstOrDefault();

        CtxProgressItem.IsEnabled = first is not null;
        CtxOpenFileItem.IsEnabled = first is not null && first.Status == DownloadStatus.Completed;
        CtxOpenFolderItem.IsEnabled = first is not null;
        CtxResumeItem.IsEnabled = selected.Any(r => r.Status is not (DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging or DownloadStatus.Completed));
        CtxPauseItem.IsEnabled = selected.Any(r => r.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Queued);
        CtxRedownloadItem.IsEnabled = hasAny;
        MoveToQueueMenu.IsEnabled = hasAny;
        CtxCopyUrlItem.IsEnabled = first is not null;
        CtxPropertiesItem.IsEnabled = first is not null;
        CtxDeleteListItem.IsEnabled = hasAny;
        CtxDeleteDiskItem.IsEnabled = hasAny;
    }

    private List<DownloadRowViewModel> GetSelectedRows() =>
        DownloadsList.SelectedItems?.OfType<DownloadRowViewModel>().ToList() ?? [];

    private void CategoryTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _manager is null) return;
        if (CategoryTree.SelectedItem is TreeViewItem tvi && tvi.Tag is string tag)
        {
            _currentFilterTag = tag;
            RebuildRows();
        }
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _manager is null) return;
        RebuildRows();
    }

    private void DownloadsList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is null) return;

        if (row.Status == DownloadStatus.Completed)
            LinuxDesktopService.OpenFile(row.Model.DestinationPath);
        else
            OpenProgressWindow(row.Model);
    }

    private void AddUrl_Click(object? sender, RoutedEventArgs e) => ShowAddUrlDialog();

    private void ResumeSelected_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
            _manager.StartDownload(row.Id);
    }

    private void PauseSelected_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
            _manager.PauseDownload(row.Id);
    }

    private void PauseAll_Click(object? sender, RoutedEventArgs e) => _manager.PauseAll();

    private void RedownloadSelected_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
            _manager.Redownload(row.Id);
    }

    private async void DeleteFromList_Click(object? sender, RoutedEventArgs e)
    {
        var selected = GetSelectedRows();
        if (selected.Count == 0) return;

        var res = await MessageDialog.ShowYesNoCancelAsync(
            this,
            $"{selected.Count} indirme listeden kaldırılsın mı?",
            "İndirmeyi Sil - TurboDM",
            "Sadece Listeden Sil",
            "Diskten de Sil",
            showCancel: true);

        if (res == MsgDialogResult.Cancel) return;
        bool deleteDisk = res == MsgDialogResult.No;

        foreach (var row in selected)
            _manager.DeleteDownload(row.Id, deleteDisk);
    }

    private async void DeleteFromDisk_Click(object? sender, RoutedEventArgs e)
    {
        var selected = GetSelectedRows();
        if (selected.Count == 0) return;

        var res = await MessageDialog.ShowYesNoCancelAsync(
            this,
            $"{selected.Count} dosya hem listeden hem diskten kalıcı olarak silinecek. Emin misiniz?",
            "Diskten Sil - TurboDM",
            "Evet, Sil",
            "Vazgeç",
            showCancel: false);
        if (res != MsgDialogResult.Yes) return;

        foreach (var row in selected)
            _manager.DeleteDownload(row.Id, deleteFromDisk: true);
    }

    private void ClearCompleted_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _manager.GetItemsSnapshot().Where(i => i.Status == DownloadStatus.Completed).ToList())
            _manager.DeleteDownload(item.Id, deleteFromDisk: false);
    }

    private void ShowProgressWindow_Click(object? sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is not null) OpenProgressWindow(row.Model);
    }

    private void OpenFile_Click(object? sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is not null) LinuxDesktopService.OpenFile(row.Model.DestinationPath);
    }

    private void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is not null) LinuxDesktopService.OpenContainingFolder(row.Model.DestinationPath);
    }

    private async void CopyUrl_Click(object? sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is null || Clipboard is null) return;
        _lastClipboardSeen = row.Url;
        try { await Clipboard.SetTextAsync(row.Url); } catch { }
    }

    private async void PropertiesSelected_Click(object? sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is null) return;
        var win = new FilePropertiesWindow(_manager, row.Model);
        await win.ShowDialog(this);
    }

    private async void BatchDownload_Click(object? sender, RoutedEventArgs e)
    {
        var win = new BatchDownloadWindow(_manager);
        await win.ShowDialog(this);
    }

    private async void SiteGrabber_Click(object? sender, RoutedEventArgs e)
    {
        var win = new SiteGrabberWindow(_manager);
        await win.ShowDialog(this);
    }

    private async void Scheduler_Click(object? sender, RoutedEventArgs e)
    {
        var win = new SchedulerWindow(_manager);
        await win.ShowDialog(this);
        RefreshQueuesSidebar();
    }

    private async void Settings_Click(object? sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_manager, _bridge);
        var saved = await win.ShowDialog<bool>(this);
        if (saved)
        {
            if (win.ThemeOrLanguageChanged)
            {
                (Application.Current as App)?.ApplyTheme(_manager.Settings.Theme);
                ApplyLocalizedLabels();
                RebuildRows();
            }
            UpdateStatusBar();
        }
    }

    private async void OpenExtensionSetup_Click(object? sender, RoutedEventArgs e)
    {
        var win = new BrowserSetupWindow();
        await win.ShowDialog(this);
    }

    private void OpenLogsFolder_Click(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(DiagnosticLogger.LogsDirectory);
        LinuxDesktopService.OpenFolder(DiagnosticLogger.LogsDirectory);
    }

    private void CreateSnapshotDump_Click(object? sender, RoutedEventArgs e)
    {
        var path = DiagnosticLogger.WriteSystemSnapshotDump(_manager.GetItemsSnapshot(), _manager.Settings, "UserMenuSnapshot");
        LinuxDesktopService.OpenContainingFolder(path);
    }

    private void ToolsDropdownBtn_Click(object? sender, RoutedEventArgs e)
    {
        ToolsMenu.Open(ToolsDropdownBtn);
    }

    private void ToggleTheme_Click(object? sender, RoutedEventArgs e)
    {
        var next = _manager.Settings.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        _manager.Settings.Theme = next;
        _manager.UpdateSettings(_manager.Settings);
        (Application.Current as App)?.ApplyTheme(next);
    }

    private void ToggleLanguage_Click(object? sender, RoutedEventArgs e)
    {
        _manager.Settings.Language = _manager.Settings.Language == AppLanguage.Turkish
            ? AppLanguage.English
            : AppLanguage.Turkish;
        _manager.UpdateSettings(_manager.Settings);
        ApplyLocalizedLabels();
        RebuildRows();
        UpdateStatusBar();
    }

    private void ApplyLocalizedLabels()
    {
        Title = LocalizationService.Get("AppTitle");
        bool tr = _manager.Settings.Language == AppLanguage.Turkish;
        TbAddUrl.Text = tr ? "Yeni İndirme" : "New Download";
        TbResume.Text = tr ? "Başlat" : "Start";
        TbPause.Text = tr ? "Durdur" : "Stop";
        TbStopAll.Text = LocalizationService.Get("StopAll");
        TbDelete.Text = LocalizationService.Get("Delete");
        TbTools.Text = tr ? "Araçlar ▾" : "Tools ▾";
        TbSettings.Text = LocalizationService.Get("Settings");
    }

    private void ToggleClipboardStatus_Click(object? sender, RoutedEventArgs e)
    {
        _manager.Settings.ClipboardMonitorEnabled = !_manager.Settings.ClipboardMonitorEnabled;
        _manager.UpdateSettings(_manager.Settings);
        UpdateStatusBar();
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.Text) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var raw = e.DataTransfer.TryGetText();
        if (string.IsNullOrWhiteSpace(raw)) return;
        var urls = BatchUrlExpander.ParseUrlList(raw);
        if (urls.Count == 1)
            ShowAddUrlDialog(urls[0]);
        else if (urls.Count > 1)
        {
            foreach (var u in urls)
                _manager.AddDownload(u, startImmediately: false);
            _manager.StartQueue("main");
        }
    }

    private void ExitMenu_Click(object? sender, RoutedEventArgs e) =>
        (Application.Current as App)?.ExitApplication();
}
