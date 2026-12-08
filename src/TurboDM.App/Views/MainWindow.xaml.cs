using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TurboDM.App.Services;
using TurboDM.App.ViewModels;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class MainWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly BrowserBridgeServer _bridge;
    private readonly ClipboardMonitorService _clipboardMonitor;
    private readonly TrayService _tray;

    private readonly ObservableCollection<DownloadRowViewModel> _visibleRows = [];
    private readonly Dictionary<string, DownloadRowViewModel> _rowLookup = new();
    private readonly Dictionary<string, DownloadProgressWindow> _progressWindows = new();

    private DropBasketWindow? _dropBasket;
    private string _currentFilterTag = "ALL";
    private readonly DispatcherTimer _refreshTimer;
    private bool _allowClose;

    public MainWindow(
        DownloadManager manager,
        BrowserBridgeServer bridge,
        ClipboardMonitorService clipboardMonitor,
        TrayService tray)
    {
        InitializeComponent();
        _manager = manager;
        _bridge = bridge;
        _clipboardMonitor = clipboardMonitor;
        _tray = tray;

        Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
            _tray.AppIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());

        DownloadsGrid.ItemsSource = _visibleRows;
        DownloadsGrid.PreviewMouseRightButtonDown += DownloadsGrid_PreviewMouseRightButtonDown;

        _clipboardMonitor.Attach(this, () => _manager.Settings);
        _clipboardMonitor.UrlDetected += OnClipboardUrlDetected;

        _manager.DownloadAdded += item => Dispatcher.InvokeAsync(() => OnDownloadAdded(item));
        _manager.DownloadUpdated += item => Dispatcher.InvokeAsync(() => OnDownloadUpdated(item));
        _manager.DownloadRemoved += item => Dispatcher.InvokeAsync(() => OnDownloadRemoved(item));
        _manager.DownloadCompleted += item => Dispatcher.InvokeAsync(() => OnDownloadCompleted(item));
        _manager.CompletionActionRequested += (act, target) =>
            Dispatcher.InvokeAsync(() => SystemPowerService.ExecutePostCompletion(act, target));
        _manager.ExternalDownloadRequested += req => Dispatcher.InvokeAsync(() => OnExternalDownloadRequested(req));
        _manager.ExternalGrabRequested += req => Dispatcher.InvokeAsync(() => OnExternalGrabRequested(req));

        _tray.OpenMainRequested += () => Dispatcher.InvokeAsync(RestoreFromTray);
        _tray.AddUrlRequested += () => Dispatcher.InvokeAsync(() => ShowAddUrlDialog());
        _tray.PauseAllRequested += () => Dispatcher.InvokeAsync(() => _manager.PauseAll());
        _tray.ToggleClipboardRequested += () => Dispatcher.InvokeAsync(() => ToggleClipboardStatus_Click(this, new RoutedEventArgs()));
        _tray.ToggleBasketRequested += () => Dispatcher.InvokeAsync(() => ToggleBasket_Click(this, new RoutedEventArgs()));
        _tray.ExitRequested += () => Dispatcher.InvokeAsync(ForceExit);

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _refreshTimer.Tick += (_, _) => PeriodicRefresh();

        Loaded += (_, _) =>
        {
            RebuildRows();
            RefreshQueuesSidebar();
            UpdateStatusBar();
            ApplyLocalizedLabels();
            _refreshTimer.Start();

            if (_manager.Settings.ShowDropBasket)
                SetDropBasketVisible(true);
        };

        Closing += MainWindow_Closing;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowAddUrlDialog();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && DownloadsGrid.IsKeyboardFocusWithin)
        {
            DeleteFromList_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    public void ForceExit()
    {
        _allowClose = true;
        _dropBasket?.Close();
        foreach (var w in _progressWindows.Values.ToList())
            w.Close();
        Close();
    }

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose && _manager.Settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
        }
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
        StatusCountText.Text = _manager.Settings.Language == AppLanguage.Turkish
            ? $"Toplam: {totalCount} dosya • {active} aktif"
            : $"Total: {totalCount} files • {active} active";
        StatusTotalSpeedText.Text = _manager.Settings.Language == AppLanguage.Turkish
            ? $"Toplam Hız: {speedText}"
            : $"Total Speed: {speedText}";

        GlobalCapBadge.Text = _manager.Settings.GlobalSpeedLimitKBps > 0
            ? $"Hız Sınırı: {_manager.Settings.GlobalSpeedLimitKBps} KB/s"
            : "Hız Sınırı: Sınırsız";

        bool clip = _manager.Settings.ClipboardMonitorEnabled;
        bool tr = _manager.Settings.Language == AppLanguage.Turkish;
        ClipboardStatusBtn.Content = tr
            ? (clip ? "Pano İzleme: Açık" : "Pano İzleme: Kapalı")
            : (clip ? "Clipboard: On" : "Clipboard: Off");

        BridgeStatusBadge.Text = tr
            ? (_bridge.IsListening ? "Tarayıcı Bağlantısı: Hazır" : "Tarayıcı Bağlantısı: Kapalı")
            : (_bridge.IsListening ? "Browser Extension: Ready" : "Browser Extension: Off");

        _tray.UpdateState(clip, _dropBasket?.IsVisible == true, active, speedText);
    }

    private void RebuildRows()
    {
        if (_manager is null) return;
        _visibleRows.Clear();
        _rowLookup.Clear();
        var query = SearchBox?.Text?.Trim() ?? string.Empty;

        foreach (var item in _manager.GetItemsSnapshot())
        {
            if (!MatchesFilter(item, query))
                continue;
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
        {
            return false;
        }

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
            QueuesNode.Items.Add(new TreeViewItem
            {
                Header = q.Name,
                Tag = $"QUEUE_{q.Id}"
            });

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

        if (_manager.Settings.ShowProgressDialog &&
            item.Status == DownloadStatus.Downloading &&
            !_progressWindows.ContainsKey(item.Id))
        {
            // Open progress window when queued item becomes active if desired
        }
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
            SystemPowerService.PlayCompletionSound();

        _tray.ShowNotification("İndirme Tamamlandı", $"{item.FileName} başarıyla indirildi.");
        UpdateStatusBar();
    }

    private void OnClipboardUrlDetected(string url)
    {
        Dispatcher.InvokeAsync(() =>
        {
            ShowAddUrlDialog(url);
        });
    }

    private void OnExternalDownloadRequested(ExternalDownloadRequest req)
    {
        _clipboardMonitor.SuppressUrl(req.Url);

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
            Owner = (IsVisible && WindowState != WindowState.Minimized && IsActive) ? this : null,
            Referer = req.Referer,
            UserAgent = req.UserAgent,
            CookieHeader = req.Cookie,
            CustomHeaders = req.Headers
        };
        dlg.ShowDialog();
    }

    private void OnExternalGrabRequested(ExternalGrabRequest req)
    {
        RestoreFromTray();
        var win = new SiteGrabberWindow(_manager, req.PageUrl, req.Links) { Owner = this };
        win.ShowDialog();
    }

    public void ShowAddUrlDialog(string? initialUrl = null)
    {
        if (string.IsNullOrWhiteSpace(initialUrl))
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    var clip = System.Windows.Clipboard.GetText()?.Trim();
                    if (Uri.TryCreate(clip, UriKind.Absolute, out var u) &&
                        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                        initialUrl = clip;
                }
            }
            catch { }
        }

        var dlg = new AddDownloadDialog(_manager, initialUrl)
        {
            Owner = (IsVisible && WindowState != WindowState.Minimized && IsActive) ? this : null
        };
        dlg.ShowDialog();
    }

    private void OpenProgressWindow(DownloadItem item)
    {
        if (_progressWindows.TryGetValue(item.Id, out var existing))
        {
            SystemPowerService.BringWindowToForeground(existing);
            return;
        }

        var win = new DownloadProgressWindow(_manager, item);
        win.Closed += (_, _) => _progressWindows.Remove(item.Id);
        win.SourceInitialized += (_, _) => SystemPowerService.PrepareForegroundActivation(win);
        bool firstRender = false;
        win.ContentRendered += (_, _) =>
        {
            if (firstRender) return;
            firstRender = true;
            SystemPowerService.BringWindowToForeground(win);
        };
        _progressWindows[item.Id] = win;
        win.Show();
    }

    private void DownloadsGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject dep) return;
        while (dep is not null && dep is not DataGridRow)
            dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);

        if (dep is DataGridRow row && row.Item is not null && !DownloadsGrid.SelectedItems.Contains(row.Item))
        {
            DownloadsGrid.SelectedItems.Clear();
            DownloadsGrid.SelectedItems.Add(row.Item);
        }
    }

    private List<DownloadRowViewModel> GetSelectedRows() =>
        DownloadsGrid.SelectedItems.Cast<DownloadRowViewModel>().ToList();

    private void CategoryTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!IsLoaded || _manager is null) return;
        if (e.NewValue is TreeViewItem tvi && tvi.Tag is string tag)
        {
            _currentFilterTag = tag;
            RebuildRows();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded || _manager is null) return;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildRows();
    }

    private void DownloadsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is null) return;

        if (row.Status == DownloadStatus.Completed)
            SystemPowerService.OpenFile(row.Model.DestinationPath);
        else
            OpenProgressWindow(row.Model);
    }

    private void AddUrl_Click(object sender, RoutedEventArgs e) => ShowAddUrlDialog();

    private void ResumeSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
            _manager.StartDownload(row.Id);
    }

    private void PauseSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
            _manager.PauseDownload(row.Id);
    }

    private void PauseAll_Click(object sender, RoutedEventArgs e) => _manager.PauseAll();

    private void RedownloadSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in GetSelectedRows())
            _manager.Redownload(row.Id);
    }

    private void DeleteFromList_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedRows();
        if (selected.Count == 0) return;

        var res = System.Windows.MessageBox.Show(
            $"{selected.Count} indirme listeden kaldırılsın mı?\n('Evet' = Sadece listeden sil, 'Hayır' = İndirilen dosyayı diskten de sil)",
            "İndirmeyi Sil - TurboDM",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Cancel) return;
        bool deleteDisk = res == MessageBoxResult.No;

        foreach (var row in selected)
            _manager.DeleteDownload(row.Id, deleteDisk);
    }

    private void DeleteFromDisk_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedRows();
        if (selected.Count == 0) return;
        if (System.Windows.MessageBox.Show(
                $"{selected.Count} dosya hem listeden hem diskten kalıcı olarak silinecek. Emin misiniz?",
                "Diskten Sil - TurboDM",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        foreach (var row in selected)
            _manager.DeleteDownload(row.Id, deleteFromDisk: true);
    }

    private void ClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        var completed = _manager.GetItemsSnapshot().Where(i => i.Status == DownloadStatus.Completed).ToList();
        foreach (var item in completed)
            _manager.DeleteDownload(item.Id, deleteFromDisk: false);
    }

    private void ShowProgressWindow_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is not null) OpenProgressWindow(row.Model);
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is not null) SystemPowerService.OpenFile(row.Model.DestinationPath);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is not null) SystemPowerService.OpenContainingFolder(row.Model.DestinationPath);
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is null) return;
        _clipboardMonitor.SuppressUrl(row.Url);
        SystemPowerService.TrySetClipboardText(row.Url);
    }

    private void PropertiesSelected_Click(object sender, RoutedEventArgs e)
    {
        var row = GetSelectedRows().FirstOrDefault();
        if (row is null) return;
        var win = new FilePropertiesWindow(_manager, row.Model) { Owner = this };
        win.ShowDialog();
    }

    private void BatchDownload_Click(object sender, RoutedEventArgs e)
    {
        var win = new BatchDownloadWindow(_manager) { Owner = this };
        win.ShowDialog();
    }

    private void SiteGrabber_Click(object sender, RoutedEventArgs e)
    {
        var win = new SiteGrabberWindow(_manager) { Owner = this };
        win.ShowDialog();
    }

    private void Scheduler_Click(object sender, RoutedEventArgs e)
    {
        var win = new SchedulerWindow(_manager) { Owner = this };
        win.ShowDialog();
        RefreshQueuesSidebar();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_manager, _bridge) { Owner = this };
        if (win.ShowDialog() == true)
        {
            if (win.ThemeOrLanguageChanged)
            {
                ((App)System.Windows.Application.Current).ApplyTheme(_manager.Settings.Theme);
                ApplyLocalizedLabels();
                RebuildRows();
            }
            SetDropBasketVisible(_manager.Settings.ShowDropBasket);
            UpdateStatusBar();
        }
    }

    private void ToggleBasket_Click(object sender, RoutedEventArgs e)
    {
        bool show = _dropBasket is null || !_dropBasket.IsVisible;
        _manager.Settings.ShowDropBasket = show;
        _manager.UpdateSettings(_manager.Settings);
        SetDropBasketVisible(show);
        UpdateStatusBar();
    }

    private void SetDropBasketVisible(bool visible)
    {
        if (visible)
        {
            if (_dropBasket is null)
            {
                _dropBasket = new DropBasketWindow(_manager);
                _dropBasket.UrlDropped += url => Dispatcher.InvokeAsync(() => ShowAddUrlDialog(url));
                _dropBasket.OpenMainRequested += () => Dispatcher.InvokeAsync(RestoreFromTray);
                _dropBasket.BasketHidden += () =>
                {
                    _manager.Settings.ShowDropBasket = false;
                    _manager.UpdateSettings(_manager.Settings);
                    UpdateStatusBar();
                };
            }
            _dropBasket.Show();
        }
        else
        {
            _dropBasket?.Hide();
        }
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        var next = _manager.Settings.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        _manager.Settings.Theme = next;
        _manager.UpdateSettings(_manager.Settings);
        ((App)System.Windows.Application.Current).ApplyTheme(next);
    }

    private void ToggleLanguage_Click(object sender, RoutedEventArgs e)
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
        TbAddUrl.Text = _manager.Settings.Language == AppLanguage.Turkish ? "Yeni İndirme" : "New Download";
        TbResume.Text = _manager.Settings.Language == AppLanguage.Turkish ? "Başlat" : "Start";
        TbPause.Text = _manager.Settings.Language == AppLanguage.Turkish ? "Duraklat" : "Pause";
        TbStopAll.Text = LocalizationService.Get("StopAll");
        TbDelete.Text = LocalizationService.Get("Delete");
        TbTools.Text = _manager.Settings.Language == AppLanguage.Turkish ? "Araçlar ▾" : "Tools ▾";
        TbSettings.Text = LocalizationService.Get("Settings");
    }

    private void ToolsDropdownBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ToolsMenu is not null)
        {
            ToolsMenu.PlacementTarget = ToolsDropdownBtn;
            ToolsMenu.IsOpen = true;
        }
    }

    private void BridgeStatusBadge_Click(object sender, MouseButtonEventArgs e) => OpenExtensionFolder_Click(sender, e);

    private void ToggleClipboardStatus_Click(object sender, RoutedEventArgs e)
    {
        _manager.Settings.ClipboardMonitorEnabled = !_manager.Settings.ClipboardMonitorEnabled;
        _manager.UpdateSettings(_manager.Settings);
        UpdateStatusBar();
    }

    private void OpenExtensionFolder_Click(object sender, RoutedEventArgs e)
    {
        var win = new BrowserSetupWindow { Owner = this };
        win.ShowDialog();
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e) =>
        SystemPowerService.OpenFolder(DiagnosticLogger.LogsDirectory);

    private void CreateSnapshotDump_Click(object sender, RoutedEventArgs e)
    {
        var path = DiagnosticLogger.WriteSystemSnapshotDump(_manager.GetItemsSnapshot(), _manager.Settings, "UserMenuSnapshot");
        SystemPowerService.OpenContainingFolder(path);
    }

    private void MainWindow_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.UnicodeText) ||
            e.Data.GetDataPresent(System.Windows.DataFormats.Text))
            e.Effects = System.Windows.DragDropEffects.Copy;
        else
            e.Effects = System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void MainWindow_Drop(object sender, System.Windows.DragEventArgs e)
    {
        var raw = (e.Data.GetData(System.Windows.DataFormats.UnicodeText) ?? e.Data.GetData(System.Windows.DataFormats.Text)) as string;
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

    private void ExitMenu_Click(object sender, RoutedEventArgs e) => ForceExit();
}
