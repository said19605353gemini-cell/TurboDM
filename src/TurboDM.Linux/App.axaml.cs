using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using TurboDM.Core.Models;
using TurboDM.Core.Services;
using TurboDM.Linux.Services;
using TurboDM.Linux.Views;

namespace TurboDM.Linux;

public sealed class App : Application
{
    private FileStream? _lockFile;
    private DownloadManager? _manager;
    private BrowserBridgeServer? _bridge;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _trayClipItem;
    private MainWindow? _mainWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (!AcquireInstanceLock())
            {
                desktop.Shutdown();
                return;
            }

            AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
            {
                if (exArgs.ExceptionObject is Exception ex)
                    DiagnosticLogger.LogException("UnhandledCrash", ex);
            };
            TaskScheduler.UnobservedTaskException += (_, exArgs) =>
                DiagnosticLogger.LogException("UnobservedTask", exArgs.Exception);

            _manager = new DownloadManager();
            DiagnosticLogger.Log("Startup",
                $"TurboDM Linux başladı | yt-dlp={VideoSiteService.FindYtDlpExecutable(_manager.Settings) ?? "<none>"} | " +
                $"ffmpeg={VideoSiteService.FindFfmpegExecutable(_manager.Settings) ?? "<none>"} | " +
                $"JS={VideoSiteService.FindJsRuntimeSpec() ?? "<none>"}");
            ApplyTheme(_manager.Settings.Theme);

            _bridge = new BrowserBridgeServer(_manager);
            if (_manager.Settings.BrowserBridgeEnabled)
                _bridge.Start(_manager.Settings.BrowserBridgePort);

            _mainWindow = new MainWindow(_manager, _bridge);
            desktop.MainWindow = _mainWindow;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            SetupTrayIcon(desktop);

            bool startMinimized = Program.StartupArgs.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
            if (!startMinimized)
                _mainWindow.Show();

            var urlArg = Program.StartupArgs.FirstOrDefault(a =>
                Uri.TryCreate(a, UriKind.Absolute, out var u) &&
                (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps));
            if (urlArg is not null)
                Dispatcher.UIThread.Post(() => _mainWindow.ShowAddUrlDialog(urlArg));

            desktop.Exit += (_, _) => Cleanup();
        }

        base.OnFrameworkInitializationCompleted();
    }

    public void ApplyTheme(AppTheme theme)
    {
        RequestedThemeVariant = theme == AppTheme.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    public void UpdateTrayState(bool clipboardEnabled, int activeCount, string speedText)
    {
        if (_trayClipItem is not null)
            _trayClipItem.Header = clipboardEnabled ? "Pano İzleme: Açık" : "Pano İzleme: Kapalı";
        if (_trayIcon is not null)
            _trayIcon.ToolTipText = activeCount > 0 ? $"TurboDM | {activeCount} aktif • {speedText}" : "TurboDM - Hazır";
    }

    public void ExitApplication()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _mainWindow?.PrepareForForceExit();
            desktop.Shutdown();
        }
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            var menu = new NativeMenu();

            var openItem = new NativeMenuItem("TurboDM Penceresini Aç");
            openItem.Click += (_, _) => Dispatcher.UIThread.Post(() => _mainWindow?.RestoreFromTray());
            menu.Add(openItem);

            var addItem = new NativeMenuItem("Yeni İndirme...");
            addItem.Click += (_, _) => Dispatcher.UIThread.Post(() => _mainWindow?.ShowAddUrlDialog());
            menu.Add(addItem);

            var pauseAllItem = new NativeMenuItem("Tümünü Durdur");
            pauseAllItem.Click += (_, _) => Dispatcher.UIThread.Post(() => _manager?.PauseAll());
            menu.Add(pauseAllItem);

            menu.Add(new NativeMenuItemSeparator());

            _trayClipItem = new NativeMenuItem("Pano İzleme: Açık");
            _trayClipItem.Click += (_, _) => Dispatcher.UIThread.Post(() => _mainWindow?.ToggleClipboardFromTray());
            menu.Add(_trayClipItem);

            menu.Add(new NativeMenuItemSeparator());

            var exitItem = new NativeMenuItem("Çıkış");
            exitItem.Click += (_, _) => Dispatcher.UIThread.Post(ExitApplication);
            menu.Add(exitItem);

            using var iconStream = AssetLoader.Open(new Uri("avares://TurboDM/Assets/turbodm.png"));
            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "TurboDM - İndirme Yöneticisi",
                Menu = menu,
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => Dispatcher.UIThread.Post(() => _mainWindow?.RestoreFromTray());
            TrayIcon.SetIcons(this, [_trayIcon]);
        }
        catch
        {
            // Tray may be unavailable in minimal window managers; MainWindow remains accessible
        }
    }

    private bool AcquireInstanceLock()
    {
        try
        {
            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TurboDM");
            Directory.CreateDirectory(dataDir);
            var lockPath = Path.Combine(dataDir, "turbodm.lock");
            _lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void Cleanup()
    {
        _trayIcon?.Dispose();
        _bridge?.Stop();
        if (_manager is not null)
            _manager.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _lockFile?.Dispose();
    }
}
