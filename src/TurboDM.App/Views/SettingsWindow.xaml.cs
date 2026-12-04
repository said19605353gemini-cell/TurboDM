using System.Windows;
using TurboDM.App.Services;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App.Views;

public partial class SettingsWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly BrowserBridgeServer _bridge;

    public bool ThemeOrLanguageChanged { get; private set; }

    public SettingsWindow(DownloadManager manager, BrowserBridgeServer bridge)
    {
        InitializeComponent();
        _manager = manager;
        _bridge = bridge;

        LangCombo.ItemsSource = new[]
        {
            new KeyValuePair<AppLanguage, string>(AppLanguage.Turkish, "Türkçe"),
            new KeyValuePair<AppLanguage, string>(AppLanguage.English, "English")
        };
        LangCombo.DisplayMemberPath = "Value";
        LangCombo.SelectedValuePath = "Key";

        ThemeCombo.ItemsSource = new[]
        {
            new KeyValuePair<AppTheme, string>(AppTheme.Dark, "Koyu Tema (Modern Dark)"),
            new KeyValuePair<AppTheme, string>(AppTheme.Light, "Açık Tema (Clean Light)")
        };
        ThemeCombo.DisplayMemberPath = "Value";
        ThemeCombo.SelectedValuePath = "Key";

        ProxyModeCombo.ItemsSource = new[]
        {
            new KeyValuePair<ProxyMode, string>(ProxyMode.System, "Sistem Proxy'sini Kullan"),
            new KeyValuePair<ProxyMode, string>(ProxyMode.None, "Proxy Yok (Doğrudan)"),
            new KeyValuePair<ProxyMode, string>(ProxyMode.Manual, "Özel Proxy Sunucusu")
        };
        ProxyModeCombo.DisplayMemberPath = "Value";
        ProxyModeCombo.SelectedValuePath = "Key";

        DuplicateRuleCombo.ItemsSource = new[]
        {
            new KeyValuePair<DuplicateFileRule, string>(DuplicateFileRule.AutoRename, "Otomatik yeniden adlandır: dosya (1).ext"),
            new KeyValuePair<DuplicateFileRule, string>(DuplicateFileRule.Overwrite, "Mevcut dosyanın üzerine yaz")
        };
        DuplicateRuleCombo.DisplayMemberPath = "Value";
        DuplicateRuleCombo.SelectedValuePath = "Key";

        LoadFromSettings(_manager.Settings);
    }

    private void LoadFromSettings(AppSettings s)
    {
        LangCombo.SelectedValue = s.Language;
        ThemeCombo.SelectedValue = s.Theme;
        ClipboardMonitorCheck.IsChecked = s.ClipboardMonitorEnabled;
        ExtensionsBox.Text = string.Join(", ", s.MonitoredExtensions);
        ShowDropBasketCheck.IsChecked = s.ShowDropBasket;
        MinimizeToTrayCheck.IsChecked = s.MinimizeToTrayOnClose;
        StartWithWindowsCheck.IsChecked = s.StartWithWindows;
        ShowProgressDialogCheck.IsChecked = s.ShowProgressDialog;
        AutoCloseProgressCheck.IsChecked = s.AutoCloseProgressDialog;
        PlaySoundCheck.IsChecked = s.PlaySoundOnComplete;

        MaxConnBox.Text = s.MaxConnectionsPerDownload.ToString();
        GlobalSpeedBox.Text = s.GlobalSpeedLimitKBps.ToString();
        TimeoutBox.Text = s.ConnectTimeoutSeconds.ToString();
        RetriesBox.Text = s.MaxRetries.ToString();
        UserAgentBox.Text = s.CustomUserAgent;

        ProxyModeCombo.SelectedValue = s.ProxyMode;
        ProxyHostBox.Text = s.ProxyHost ?? string.Empty;
        ProxyPortBox.Text = s.ProxyPort.ToString();
        ProxyUserBox.Text = s.ProxyUsername ?? string.Empty;
        ProxyPassBox.Text = s.ProxyPassword ?? string.Empty;

        DefaultDirBox.Text = s.DefaultSaveDirectory;
        TempDirBox.Text = s.TempDirectory;
        UseCatSubfoldersCheck.IsChecked = s.UseCategorySubfolders;
        DuplicateRuleCombo.SelectedValue = s.DuplicateRule;

        BridgeEnabledCheck.IsChecked = s.BrowserBridgeEnabled;
        BridgePortBox.Text = s.BrowserBridgePort.ToString();
        BridgeStatusText.Text = _bridge.IsListening
            ? $"Dinleniyor (127.0.0.1:{_bridge.Port})"
            : "Kapalı";

        CustomYtDlpBox.Text = s.CustomYtDlpPath ?? string.Empty;
        CustomFfmpegBox.Text = s.CustomFfmpegPath ?? string.Empty;
        RefreshVideoToolsStatus();
    }

    private void RefreshVideoToolsStatus()
    {
        var yt = VideoSiteService.FindYtDlpExecutable(_manager.Settings) ?? VideoSiteService.FindPythonYtDlpDir();
        YtDlpStatusText.Text = yt is not null ? $"Kurulu: {yt}" : "Kurulu değil (YouTube ve video siteleri için gerekli)";

        var ff = VideoSiteService.FindFfmpegExecutable(_manager.Settings);
        FfmpegStatusText.Text = ff is not null ? $"Kurulu: {ff}" : "Kurulu değil (1080p/4K birleştirme ve MP3 için önerilir)";
    }

    private async void DownloadYtDlpSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        DownloadYtDlpSettingsBtn.IsEnabled = false;
        YtDlpStatusText.Text = "yt-dlp.exe indiriliyor...";
        try
        {
            var svc = new VideoSiteService();
            var prog = new Progress<double>(p => YtDlpStatusText.Text = $"yt-dlp.exe indiriliyor: %{p:0}");
            await svc.InstallYtDlpAsync(_manager.Settings, prog, CancellationToken.None);
            RefreshVideoToolsStatus();
        }
        catch (Exception ex)
        {
            YtDlpStatusText.Text = $"Hata: {ex.Message}";
        }
        finally
        {
            DownloadYtDlpSettingsBtn.IsEnabled = true;
        }
    }

    private async void DownloadFfmpegSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        DownloadFfmpegSettingsBtn.IsEnabled = false;
        FfmpegStatusText.Text = "FFmpeg paketi indiriliyor (yaklaşık 90 MB)...";
        try
        {
            var svc = new VideoSiteService();
            var prog = new Progress<double>(p => FfmpegStatusText.Text = $"FFmpeg indiriliyor ve çıkarılıyor: %{p:0}");
            await svc.InstallFfmpegAsync(_manager.Settings, prog, CancellationToken.None);
            RefreshVideoToolsStatus();
        }
        catch (Exception ex)
        {
            FfmpegStatusText.Text = $"Hata: {ex.Message}";
        }
        finally
        {
            DownloadFfmpegSettingsBtn.IsEnabled = true;
        }
    }

    private void BrowseDefaultDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = DefaultDirBox.Text };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            DefaultDirBox.Text = dlg.SelectedPath;
    }

    private void BrowseTempDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = TempDirBox.Text };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            TempDirBox.Text = dlg.SelectedPath;
    }

    private void OpenExtFolder_Click(object sender, RoutedEventArgs e)
    {
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "BrowserExtension")),
            Path.Combine(AppContext.BaseDirectory, "BrowserExtension"),
            @"C:\Users\SaidNurs\.gemini\antigravity\scratch\TurboDM\BrowserExtension"
        };
        var folder = candidates.FirstOrDefault(Directory.Exists);
        if (folder is not null)
            SystemPowerService.OpenFolder(folder);
        else
            System.Windows.MessageBox.Show("BrowserExtension klasörü bulunamadı.", "TurboDM", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = _manager.Settings;
        var oldTheme = s.Theme;
        var oldLang = s.Language;
        var oldBridgeEnabled = s.BrowserBridgeEnabled;
        var oldPort = s.BrowserBridgePort;

        if (LangCombo.SelectedValue is AppLanguage lang) s.Language = lang;
        if (ThemeCombo.SelectedValue is AppTheme theme) s.Theme = theme;

        s.ClipboardMonitorEnabled = ClipboardMonitorCheck.IsChecked == true;
        s.MonitoredExtensions = ExtensionsBox.Text
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.StartsWith('.') ? x : "." + x)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        s.ShowDropBasket = ShowDropBasketCheck.IsChecked == true;
        s.MinimizeToTrayOnClose = MinimizeToTrayCheck.IsChecked == true;
        s.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        s.ShowProgressDialog = ShowProgressDialogCheck.IsChecked == true;
        s.AutoCloseProgressDialog = AutoCloseProgressCheck.IsChecked == true;
        s.PlaySoundOnComplete = PlaySoundCheck.IsChecked == true;

        if (int.TryParse(MaxConnBox.Text.Trim(), out int maxConn)) s.MaxConnectionsPerDownload = Math.Clamp(maxConn, 1, 32);
        if (long.TryParse(GlobalSpeedBox.Text.Trim(), out long speedCap)) s.GlobalSpeedLimitKBps = Math.Max(0, speedCap);
        if (int.TryParse(TimeoutBox.Text.Trim(), out int timeout)) s.ConnectTimeoutSeconds = Math.Clamp(timeout, 5, 120);
        if (int.TryParse(RetriesBox.Text.Trim(), out int retries)) s.MaxRetries = Math.Clamp(retries, 0, 20);
        if (!string.IsNullOrWhiteSpace(UserAgentBox.Text)) s.CustomUserAgent = UserAgentBox.Text.Trim();

        if (ProxyModeCombo.SelectedValue is ProxyMode pm) s.ProxyMode = pm;
        s.ProxyHost = ProxyHostBox.Text.Trim();
        if (int.TryParse(ProxyPortBox.Text.Trim(), out int pPort)) s.ProxyPort = Math.Clamp(pPort, 1, 65535);
        s.ProxyUsername = ProxyUserBox.Text.Trim();
        s.ProxyPassword = ProxyPassBox.Text;

        if (!string.IsNullOrWhiteSpace(DefaultDirBox.Text))
        {
            var prevRoot = s.DefaultSaveDirectory;
            s.DefaultSaveDirectory = DefaultDirBox.Text.Trim();
            if (!string.Equals(prevRoot, s.DefaultSaveDirectory, StringComparison.OrdinalIgnoreCase))
            {
                s.CategoryDirectories[DownloadCategory.Compressed] = Path.Combine(s.DefaultSaveDirectory, "Compressed");
                s.CategoryDirectories[DownloadCategory.Documents] = Path.Combine(s.DefaultSaveDirectory, "Documents");
                s.CategoryDirectories[DownloadCategory.Music] = Path.Combine(s.DefaultSaveDirectory, "Music");
                s.CategoryDirectories[DownloadCategory.Programs] = Path.Combine(s.DefaultSaveDirectory, "Programs");
                s.CategoryDirectories[DownloadCategory.Video] = Path.Combine(s.DefaultSaveDirectory, "Video");
                s.CategoryDirectories[DownloadCategory.Other] = s.DefaultSaveDirectory;
            }
        }
        if (!string.IsNullOrWhiteSpace(TempDirBox.Text)) s.TempDirectory = TempDirBox.Text.Trim();
        s.UseCategorySubfolders = UseCatSubfoldersCheck.IsChecked == true;
        if (DuplicateRuleCombo.SelectedValue is DuplicateFileRule dr) s.DuplicateRule = dr;

        s.BrowserBridgeEnabled = BridgeEnabledCheck.IsChecked == true;
        if (int.TryParse(BridgePortBox.Text.Trim(), out int bPort)) s.BrowserBridgePort = Math.Clamp(bPort, 1024, 65535);

        s.CustomYtDlpPath = string.IsNullOrWhiteSpace(CustomYtDlpBox.Text) ? null : CustomYtDlpBox.Text.Trim();
        s.CustomFfmpegPath = string.IsNullOrWhiteSpace(CustomFfmpegBox.Text) ? null : CustomFfmpegBox.Text.Trim();

        _manager.UpdateSettings(s);
        SystemPowerService.SetStartWithWindows(s.StartWithWindows);

        if (oldBridgeEnabled != s.BrowserBridgeEnabled || oldPort != s.BrowserBridgePort)
        {
            if (s.BrowserBridgeEnabled) _bridge.Start(s.BrowserBridgePort);
            else _bridge.Stop();
        }

        ThemeOrLanguageChanged = oldTheme != s.Theme || oldLang != s.Language;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
