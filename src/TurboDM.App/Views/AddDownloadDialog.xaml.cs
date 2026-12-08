using System.Windows;
using System.Windows.Controls;
using TurboDM.App.Services;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class AddDownloadDialog : Window
{
    private readonly DownloadManager _manager;
    private readonly UrlProbeService _probeService = new();
    private readonly VideoSiteService _videoService = new();
    private CancellationTokenSource? _probeCts;
    private UrlProbeResult? _lastProbe;
    private bool _userEditedFileName;
    private readonly bool _forceVideoPage;
    private readonly bool _preferAudioOnly;
    private readonly string? _preferredQuality;

    public string? Referer { get; set; }
    public string? UserAgent { get; set; }
    public string? CookieHeader { get; set; }
    public Dictionary<string, string>? CustomHeaders { get; set; }
    public DownloadItem? CreatedItem { get; private set; }

    public AddDownloadDialog(
        DownloadManager manager,
        string? initialUrl = null,
        string? suggestedFileName = null,
        bool isVideoPage = false,
        bool audioOnly = false,
        string? preferredQuality = null,
        string? suggestedTitle = null,
        string? description = null)
    {
        InitializeComponent();
        _manager = manager;
        _forceVideoPage = isVideoPage;
        _preferAudioOnly = audioOnly;
        _preferredQuality = preferredQuality;

        bool initialForegroundApplied = false;
        SourceInitialized += (_, _) => SystemPowerService.PrepareForegroundActivation(this);
        ContentRendered += (_, _) =>
        {
            if (initialForegroundApplied)
                return;
            initialForegroundApplied = true;
            SystemPowerService.BringWindowToForeground(this, recenterIfOutOfBounds: Owner is null);
        };

        var queues = _manager.GetQueuesSnapshot();
        QueueCombo.ItemsSource = queues;
        QueueCombo.DisplayMemberPath = nameof(DownloadQueue.Name);
        QueueCombo.SelectedValuePath = nameof(DownloadQueue.Id);
        QueueCombo.SelectedIndex = 0;

        ConnectionsSlider.Value = Math.Clamp(_manager.Settings.MaxConnectionsPerDownload, 1, 32);
        SaveDirTextBox.Text = _manager.Settings.DefaultSaveDirectory;

        if (!string.IsNullOrWhiteSpace(description))
            DescriptionTextBox.Text = description.Trim();

        if (!string.IsNullOrWhiteSpace(suggestedFileName))
        {
            FileNameTextBox.Text = CategoryClassifier.SanitizeFileName(suggestedFileName);
            _userEditedFileName = true;
            UpdateSaveDirForFileName(FileNameTextBox.Text);
        }
        else if (!string.IsNullOrWhiteSpace(suggestedTitle))
        {
            var ext = preferredQuality?.Equals("mp3", StringComparison.OrdinalIgnoreCase) == true
                ? ".mp3"
                : (preferredQuality?.Equals("m4a", StringComparison.OrdinalIgnoreCase) == true || audioOnly ? ".m4a" : ".mp4");
            FileNameTextBox.Text = CategoryClassifier.SanitizeFileName(suggestedTitle.Trim()) + ext;
            UpdateSaveDirForFileName(FileNameTextBox.Text);
        }

        FileNameTextBox.TextChanged += (_, _) =>
        {
            if (FileNameTextBox.IsFocused)
                _userEditedFileName = true;
        };

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            UrlTextBox.Text = initialUrl.Trim();
            if (_forceVideoPage || VideoSiteService.IsKnownVideoSiteUrl(UrlTextBox.Text))
            {
                var presets = VideoSiteService.CreateStandardPresets();
                QualityLabel.Visibility = Visibility.Visible;
                QualityCombo.Visibility = Visibility.Visible;
                QualityCombo.ItemsSource = presets;
                QualityCombo.DisplayMemberPath = nameof(VideoFormatInfo.DisplayName);
                SelectPreferredQuality(presets);
            }
            Loaded += async (_, _) => await ProbeCurrentUrlAsync();
        }
        else
        {
            Loaded += (_, _) => UrlTextBox.Focus();
        }
    }

    private void ConnectionsSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ConnectionsLabel is not null)
            ConnectionsLabel.Text = $"İndirme Hızı Bağlantısı: {(int)e.NewValue}";
    }

    private async void ProbeButton_Click(object sender, RoutedEventArgs e)
    {
        await ProbeCurrentUrlAsync();
    }

    private async Task ProbeCurrentUrlAsync()
    {
        var url = UrlTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;

        _probeCts?.Cancel();
        _probeCts = new CancellationTokenSource();
        var ct = _probeCts.Token;

        ProbeStatusText.Text = "Dosya / video bilgileri kontrol ediliyor...";
        ProbeButton.IsEnabled = false;
        ToolsBanner.Visibility = Visibility.Collapsed;

        try
        {
            var template = new DownloadItem
            {
                Url = url,
                IsVideoPage = _forceVideoPage || VideoSiteService.IsKnownVideoSiteUrl(url),
                Referer = Referer,
                UserAgent = UserAgent,
                CookieHeader = CookieHeader,
                CustomHeaders = CustomHeaders ?? new()
            };

            var res = await _probeService.ProbeAsync(url, _manager.Settings, template, ct);
            if (ct.IsCancellationRequested) return;

            _lastProbe = res;
            ToolsBanner.Visibility = res.VideoToolsMissing ? Visibility.Visible : Visibility.Collapsed;

            if (!res.Success)
            {
                ProbeStatusText.Text = $"Bilgi alınamadı: {res.ErrorMessage}";
                FileSizeText.Text = "Bilinmiyor";
                ResumableText.Text = "";
                return;
            }

            if (!_userEditedFileName || string.IsNullOrWhiteSpace(FileNameTextBox.Text))
                FileNameTextBox.Text = res.FileName;

            UpdateSaveDirForFileName(FileNameTextBox.Text);

            FileSizeText.Text = res.TotalBytes >= 0 ? CategoryClassifier.FormatBytes(res.TotalBytes) : "İndirilirken belirlenecek";
            ResumableText.Text = res.IsResumable ? "(Duraklatıp devam ettirilebilir)" : "(Tek parça akış)";

            if (res.IsVideoPage && res.VideoFormats.Count > 0)
            {
                ProbeStatusText.Text = $"Hazır: {res.VideoTitle ?? res.FileName}";
                QualityLabel.Visibility = Visibility.Visible;
                QualityCombo.Visibility = Visibility.Visible;
                QualityCombo.ItemsSource = res.VideoFormats;
                QualityCombo.DisplayMemberPath = nameof(VideoFormatInfo.DisplayName);
                SelectPreferredQuality(res.VideoFormats);
            }
            else if (res.IsHlsPlaylist && res.HlsVariants.Count > 0)
            {
                ProbeStatusText.Text = "HLS Video Akışı (.m3u8) tespit edildi!";
                QualityLabel.Visibility = Visibility.Visible;
                QualityCombo.Visibility = Visibility.Visible;
                QualityCombo.ItemsSource = res.HlsVariants;
                QualityCombo.DisplayMemberPath = nameof(HlsVariantInfo.DisplayName);
                QualityCombo.SelectedIndex = 0;
            }
            else
            {
                ProbeStatusText.Text = "Dosya bilgisi başarıyla alındı.";
                QualityLabel.Visibility = Visibility.Collapsed;
                QualityCombo.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            ProbeButton.IsEnabled = true;
        }
    }

    private void SelectPreferredQuality(List<VideoFormatInfo> formats)
    {
        if (formats.Count == 0) return;

        int idx = 0;
        if (!string.IsNullOrWhiteSpace(_preferredQuality))
        {
            var q = _preferredQuality.Trim().ToLowerInvariant();
            if (q == "mp3")
            {
                idx = formats.FindIndex(f => f.FormatSelector == "__AUDIO_MP3__");
            }
            else if (q == "m4a")
            {
                idx = formats.FindIndex(f => f.IsAudioOnly && f.Extension.Equals("m4a", StringComparison.OrdinalIgnoreCase));
            }
            else if (int.TryParse(q, out int targetH))
            {
                idx = formats.FindIndex(f => f.Height == targetH);
                if (idx < 0)
                    idx = formats.FindIndex(f => f.Height.HasValue && f.Height <= targetH);
            }
        }
        else if (_preferAudioOnly)
        {
            idx = formats.FindIndex(f => f.IsAudioOnly);
        }

        QualityCombo.SelectedIndex = Math.Max(0, idx);
    }

    private void QualityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (QualityCombo.SelectedItem is VideoFormatInfo fmt)
        {
            if (fmt.EstimatedBytes > 0)
                FileSizeText.Text = $"~{CategoryClassifier.FormatBytes(fmt.EstimatedBytes)}";

            if (!string.IsNullOrWhiteSpace(FileNameTextBox.Text))
            {
                var baseName = Path.GetFileNameWithoutExtension(FileNameTextBox.Text);
                if (!string.IsNullOrWhiteSpace(baseName))
                {
                    FileNameTextBox.Text = $"{baseName}.{fmt.Extension}";
                    UpdateSaveDirForFileName(FileNameTextBox.Text);
                }
            }
        }
    }

    private async void InstallYtDlpBtn_Click(object sender, RoutedEventArgs e)
    {
        InstallYtDlpBtn.IsEnabled = false;
        InstallToolsProgressText.Text = "Resmi yt-dlp.exe indiriliyor...";

        try
        {
            var progress = new Progress<double>(pct =>
                InstallToolsProgressText.Text = $"yt-dlp.exe indiriliyor: %{pct:0}");
            await _videoService.InstallYtDlpAsync(_manager.Settings, progress, CancellationToken.None);
            InstallToolsProgressText.Text = "yt-dlp başarıyla kuruldu! Video kaliteleri sorgulanıyor...";
            ToolsBanner.Visibility = Visibility.Collapsed;
            await ProbeCurrentUrlAsync();
        }
        catch (Exception ex)
        {
            InstallToolsProgressText.Text = $"İndirme hatası: {ex.Message}";
            InstallYtDlpBtn.IsEnabled = true;
        }
    }

    private void UpdateSaveDirForFileName(string fileName)
    {
        var cat = CategoryClassifier.Classify(fileName, _lastProbe?.ContentType);
        SaveDirTextBox.Text = _manager.Settings.GetTargetDirectory(cat);
    }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "İndirme Klasörünü Seçin",
            SelectedPath = Directory.Exists(SaveDirTextBox.Text) ? SaveDirTextBox.Text : _manager.Settings.DefaultSaveDirectory
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            SaveDirTextBox.Text = dlg.SelectedPath;
    }

    private void StartButton_Click(object sender, RoutedEventArgs e) => CommitAndClose(startNow: true);
    private void LaterButton_Click(object sender, RoutedEventArgs e) => CommitAndClose(startNow: false);
    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _probeCts?.Cancel();
        DialogResult = false;
    }

    private void CommitAndClose(bool startNow)
    {
        var url = UrlTextBox.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) ||
            (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
        {
            System.Windows.MessageBox.Show("Lütfen geçerli bir HTTP veya HTTPS adresi girin.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool isVideoPage = _forceVideoPage || (_lastProbe?.IsVideoPage == true) || VideoSiteService.IsKnownVideoSiteUrl(url);
        string? formatSelector = null;
        bool audioOnly = _preferAudioOnly;

        if (QualityCombo.Visibility == Visibility.Visible)
        {
            if (QualityCombo.SelectedItem is HlsVariantInfo variant)
            {
                url = variant.Url;
                isVideoPage = false;
            }
            else if (QualityCombo.SelectedItem is VideoFormatInfo vfmt)
            {
                formatSelector = vfmt.FormatSelector;
                audioOnly = vfmt.IsAudioOnly;

                if (vfmt.FormatSelector == "direct" && !string.IsNullOrWhiteSpace(vfmt.DirectUrl))
                {
                    url = vfmt.DirectUrl;
                    isVideoPage = false;
                }
            }
        }

        var queueId = QueueCombo.SelectedValue as string ?? "main";
        var fileName = string.IsNullOrWhiteSpace(FileNameTextBox.Text) ? null : FileNameTextBox.Text.Trim();
        var saveDir = string.IsNullOrWhiteSpace(SaveDirTextBox.Text) ? null : SaveDirTextBox.Text.Trim();

        CreatedItem = _manager.AddDownload(
            url: url,
            fileName: fileName,
            saveDirectory: saveDir,
            maxConnections: (int)ConnectionsSlider.Value,
            queueId: queueId,
            startImmediately: startNow,
            isHls: _lastProbe?.IsHlsPlaylist == true,
            referer: Referer,
            userAgent: UserAgent,
            cookie: CookieHeader,
            customHeaders: CustomHeaders,
            description: DescriptionTextBox.Text.Trim(),
            knownTotalBytes: _lastProbe?.TotalBytes,
            knownResumable: _lastProbe?.IsResumable,
            isVideoPage: isVideoPage,
            selectedFormatSelector: formatSelector,
            audioOnly: audioOnly);

        _probeCts?.Cancel();
        DialogResult = true;
    }
}
