using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TurboDM.Core.Models;
using TurboDM.Core.Services;
using TurboDM.Linux.Services;

namespace TurboDM.Linux.Views;

public sealed record EnumOption<T>(T Value, string Label);

public partial class SettingsWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly BrowserBridgeServer _bridge;

    private readonly List<EnumOption<AppLanguage>> _langs =
    [
        new(AppLanguage.Turkish, "Türkçe"),
        new(AppLanguage.English, "English")
    ];
    private readonly List<EnumOption<AppTheme>> _themes =
    [
        new(AppTheme.Dark, "Koyu Tema"),
        new(AppTheme.Light, "Açık Tema")
    ];
    private readonly List<EnumOption<ProxyMode>> _proxies =
    [
        new(ProxyMode.System, "Sistem Proxy'si"),
        new(ProxyMode.None, "Proxy Yok"),
        new(ProxyMode.Manual, "Özel Proxy")
    ];
    private readonly List<EnumOption<DuplicateFileRule>> _dupRules =
    [
        new(DuplicateFileRule.AutoRename, "Otomatik adlandır: dosya (1).ext"),
        new(DuplicateFileRule.Overwrite, "Üzerine yaz")
    ];

    public bool ThemeOrLanguageChanged { get; private set; }

    public SettingsWindow()
    {
        InitializeComponent();
        _manager = null!;
        _bridge = null!;
    }

    public SettingsWindow(DownloadManager manager, BrowserBridgeServer bridge)
    {
        InitializeComponent();
        _manager = manager;
        _bridge = bridge;

        LangCombo.ItemsSource = _langs;
        ThemeCombo.ItemsSource = _themes;
        ProxyModeCombo.ItemsSource = _proxies;
        DuplicateRuleCombo.ItemsSource = _dupRules;

        LoadFromSettings(_manager.Settings);
    }

    private void LoadFromSettings(AppSettings s)
    {
        LangCombo.SelectedItem = _langs.FirstOrDefault(x => x.Value == s.Language) ?? _langs[0];
        ThemeCombo.SelectedItem = _themes.FirstOrDefault(x => x.Value == s.Theme) ?? _themes[0];
        ClipboardMonitorCheck.IsChecked = s.ClipboardMonitorEnabled;
        ExtensionsBox.Text = string.Join(", ", s.MonitoredExtensions);
        MinimizeToTrayCheck.IsChecked = s.MinimizeToTrayOnClose;
        StartWithSystemCheck.IsChecked = s.StartWithWindows;
        ShowProgressDialogCheck.IsChecked = s.ShowProgressDialog;
        AutoCloseProgressCheck.IsChecked = s.AutoCloseProgressDialog;
        PlaySoundCheck.IsChecked = s.PlaySoundOnComplete;

        MaxConnBox.Text = s.MaxConnectionsPerDownload.ToString();
        GlobalSpeedBox.Text = s.GlobalSpeedLimitKBps.ToString();
        TimeoutBox.Text = s.ConnectTimeoutSeconds.ToString();
        RetriesBox.Text = s.MaxRetries.ToString();
        UserAgentBox.Text = s.CustomUserAgent;

        ProxyModeCombo.SelectedItem = _proxies.FirstOrDefault(x => x.Value == s.ProxyMode) ?? _proxies[0];
        ProxyHostBox.Text = s.ProxyHost ?? "";
        ProxyPortBox.Text = s.ProxyPort.ToString();
        ProxyUserBox.Text = s.ProxyUsername ?? "";
        ProxyPassBox.Text = s.ProxyPassword ?? "";

        DefaultDirBox.Text = s.DefaultSaveDirectory;
        TempDirBox.Text = s.TempDirectory;
        UseCatSubfoldersCheck.IsChecked = s.UseCategorySubfolders;
        DuplicateRuleCombo.SelectedItem = _dupRules.FirstOrDefault(x => x.Value == s.DuplicateRule) ?? _dupRules[0];

        BridgeEnabledCheck.IsChecked = s.BrowserBridgeEnabled;
        BridgePortBox.Text = s.BrowserBridgePort.ToString();
        BridgeStatusText.Text = _bridge.IsListening ? $"Hazır (Port {_bridge.Port})" : "Kapalı";

        RefreshVideoToolsStatus();
    }

    private void RefreshVideoToolsStatus()
    {
        var yt = VideoSiteService.FindYtDlpExecutable(_manager.Settings) ?? VideoSiteService.FindPythonYtDlpDir();
        YtDlpStatusText.Text = yt is not null ? $"Kurulu: {yt}" : "Kurulu değil";

        var ff = VideoSiteService.FindFfmpegExecutable(_manager.Settings);
        FfmpegStatusText.Text = ff is not null
            ? $"Kurulu: {ff}"
            : "Kurulu değil (Debian/Ubuntu'da: sudo apt install ffmpeg)";
    }

    private async void DownloadYtDlpSettingsBtn_Click(object? sender, RoutedEventArgs e)
    {
        DownloadYtDlpSettingsBtn.IsEnabled = false;
        YtDlpStatusText.Text = "İndiriliyor...";
        try
        {
            var svc = new VideoSiteService();
            var prog = new Progress<double>(p => Dispatcher.UIThread.Post(() => YtDlpStatusText.Text = $"İndiriliyor: %{p:0}"));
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

    private async void BrowseDefaultDir_Click(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Varsayılan İndirme Klasörü" });
        if (dirs.Count > 0) DefaultDirBox.Text = dirs[0].Path.LocalPath;
    }

    private async void BrowseTempDir_Click(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Geçici Klasör" });
        if (dirs.Count > 0) TempDirBox.Text = dirs[0].Path.LocalPath;
    }

    private async void OpenExtSetup_Click(object? sender, RoutedEventArgs e)
    {
        var win = new BrowserSetupWindow();
        await win.ShowDialog(this);
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        var s = _manager.Settings;
        var oldTheme = s.Theme;
        var oldLang = s.Language;
        var oldBridgeEnabled = s.BrowserBridgeEnabled;
        var oldPort = s.BrowserBridgePort;

        if (LangCombo.SelectedItem is EnumOption<AppLanguage> l) s.Language = l.Value;
        if (ThemeCombo.SelectedItem is EnumOption<AppTheme> t) s.Theme = t.Value;

        s.ClipboardMonitorEnabled = ClipboardMonitorCheck.IsChecked == true;
        s.MonitoredExtensions = (ExtensionsBox.Text ?? "")
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.StartsWith('.') ? x : "." + x)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        s.MinimizeToTrayOnClose = MinimizeToTrayCheck.IsChecked == true;
        s.StartWithWindows = StartWithSystemCheck.IsChecked == true;
        s.ShowProgressDialog = ShowProgressDialogCheck.IsChecked == true;
        s.AutoCloseProgressDialog = AutoCloseProgressCheck.IsChecked == true;
        s.PlaySoundOnComplete = PlaySoundCheck.IsChecked == true;

        if (int.TryParse(MaxConnBox.Text?.Trim(), out int maxConn)) s.MaxConnectionsPerDownload = Math.Clamp(maxConn, 1, 32);
        if (long.TryParse(GlobalSpeedBox.Text?.Trim(), out long speedCap)) s.GlobalSpeedLimitKBps = Math.Max(0, speedCap);
        if (int.TryParse(TimeoutBox.Text?.Trim(), out int timeout)) s.ConnectTimeoutSeconds = Math.Clamp(timeout, 5, 120);
        if (int.TryParse(RetriesBox.Text?.Trim(), out int retries)) s.MaxRetries = Math.Clamp(retries, 0, 20);
        if (!string.IsNullOrWhiteSpace(UserAgentBox.Text)) s.CustomUserAgent = UserAgentBox.Text.Trim();

        if (ProxyModeCombo.SelectedItem is EnumOption<ProxyMode> pm) s.ProxyMode = pm.Value;
        s.ProxyHost = ProxyHostBox.Text?.Trim();
        if (int.TryParse(ProxyPortBox.Text?.Trim(), out int pPort)) s.ProxyPort = Math.Clamp(pPort, 1, 65535);
        s.ProxyUsername = ProxyUserBox.Text?.Trim();
        s.ProxyPassword = ProxyPassBox.Text;

        if (!string.IsNullOrWhiteSpace(DefaultDirBox.Text))
        {
            var prevRoot = s.DefaultSaveDirectory;
            s.DefaultSaveDirectory = DefaultDirBox.Text.Trim();
            if (!string.Equals(prevRoot, s.DefaultSaveDirectory, StringComparison.Ordinal))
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
        if (DuplicateRuleCombo.SelectedItem is EnumOption<DuplicateFileRule> dr) s.DuplicateRule = dr.Value;

        s.BrowserBridgeEnabled = BridgeEnabledCheck.IsChecked == true;
        if (int.TryParse(BridgePortBox.Text?.Trim(), out int bPort)) s.BrowserBridgePort = Math.Clamp(bPort, 1024, 65535);

        _manager.UpdateSettings(s);
        LinuxDesktopService.SetAutostart(s.StartWithWindows);

        if (oldBridgeEnabled != s.BrowserBridgeEnabled || oldPort != s.BrowserBridgePort)
        {
            if (s.BrowserBridgeEnabled) _bridge.Start(s.BrowserBridgePort);
            else _bridge.Stop();
        }

        ThemeOrLanguageChanged = oldTheme != s.Theme || oldLang != s.Language;
        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
