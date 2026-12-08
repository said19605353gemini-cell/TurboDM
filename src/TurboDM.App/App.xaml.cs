using System.Threading;
using System.Windows;
using TurboDM.App.Services;
using TurboDM.App.Views;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

namespace TurboDM.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private DownloadManager? _manager;
    private BrowserBridgeServer? _bridge;
    private ClipboardMonitorService? _clipboardMonitor;
    private TrayService? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogFatal(exArgs.Exception);
            exArgs.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            if (exArgs.ExceptionObject is Exception ex)
                LogFatal(ex);
        };

        base.OnStartup(e);

        try
        {
            _singleInstanceMutex = new Mutex(true, @"Local\TurboDM_SingleInstance_Mutex", out bool isNew);
            if (!isNew)
            {
                System.Windows.MessageBox.Show("TurboDM zaten çalışıyor (sistem tepsisini kontrol edin).", "TurboDM",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            _manager = new DownloadManager();
            DiagnosticLogger.Log("Startup",
                $"TurboDM başladı | yt-dlp={VideoSiteService.FindYtDlpExecutable(_manager.Settings) ?? "<none>"} | " +
                $"ffmpeg={VideoSiteService.FindFfmpegExecutable(_manager.Settings) ?? "<none>"} | " +
                $"JS={VideoSiteService.FindJsRuntimeSpec() ?? "<none>"}");
            ApplyTheme(_manager.Settings.Theme);

            _bridge = new BrowserBridgeServer(_manager);
            if (_manager.Settings.BrowserBridgeEnabled)
                _bridge.Start(_manager.Settings.BrowserBridgePort);

            _clipboardMonitor = new ClipboardMonitorService();
            _tray = new TrayService();

            var mainWin = new MainWindow(_manager, _bridge, _clipboardMonitor, _tray);
            MainWindow = mainWin;

            bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
            if (!startMinimized)
                mainWin.Show();

            // Allow passing a URL directly via CLI argument
            var urlArg = e.Args.FirstOrDefault(a => Uri.TryCreate(a, UriKind.Absolute, out var u) &&
                                                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps));
            if (urlArg is not null)
                mainWin.ShowAddUrlDialog(urlArg);
        }
        catch (Exception ex)
        {
            LogFatal(ex);
            Shutdown(1);
        }
    }

    private static void LogFatal(Exception ex)
    {
        DiagnosticLogger.LogException("UnhandledCrash", ex, context: "Uygulama genel beklenmeyen hatası");
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TurboDM");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"[{DateTime.Now:O}] {ex}\n\n");
        }
        catch { }
    }

    public void ApplyTheme(AppTheme theme)
    {
        var themeUri = theme == AppTheme.Dark
            ? new Uri("Themes/DarkTheme.xaml", UriKind.Relative)
            : new Uri("Themes/LightTheme.xaml", UriKind.Relative);

        Resources.MergedDictionaries[0] = new ResourceDictionary { Source = themeUri };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _clipboardMonitor?.Dispose();
        _tray?.Dispose();
        if (_bridge is not null)
            _bridge.Stop();
        if (_manager is not null)
            _manager.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
