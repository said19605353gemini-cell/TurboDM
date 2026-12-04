using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using TurboDM.Core.Models;

namespace TurboDM.App.Services;

public sealed class ClipboardMonitorService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private HwndSource? _source;
    private string? _lastSeenUrl;
    private DateTime _lastSeenTime = DateTime.MinValue;
    private Func<AppSettings> _getSettings = () => new AppSettings();

    public event Action<string>? UrlDetected;

    public void Attach(Window window, Func<AppSettings> getSettings)
    {
        _getSettings = getSettings;
        var helper = new WindowInteropHelper(window);
        if (helper.Handle == IntPtr.Zero)
        {
            window.SourceInitialized += (_, _) => AttachInternal(new WindowInteropHelper(window).Handle);
        }
        else
        {
            AttachInternal(helper.Handle);
        }
    }

    private void AttachInternal(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _source is not null)
            return;

        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
        AddClipboardFormatListener(hwnd);
    }

    public void SuppressUrl(string url)
    {
        _lastSeenUrl = url.Trim();
        _lastSeenTime = DateTime.UtcNow;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            _ = HandleClipboardUpdateAsync();
        }
        return IntPtr.Zero;
    }

    private async Task HandleClipboardUpdateAsync()
    {
        var settings = _getSettings();
        if (!settings.ClipboardMonitorEnabled)
            return;

        string? text = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                    text = System.Windows.Clipboard.GetText()?.Trim();
                break;
            }
            catch
            {
                await Task.Delay(50);
            }
        }

        if (string.IsNullOrWhiteSpace(text) || text.Length > 2048 || text.Contains('\n') || text.Contains('\r'))
            return;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        if (string.Equals(_lastSeenUrl, text, StringComparison.Ordinal) &&
            (DateTime.UtcNow - _lastSeenTime).TotalSeconds < 10)
            return;

        var ext = Path.GetExtension(uri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(ext) ||
            !settings.MonitoredExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
            return;

        _lastSeenUrl = text;
        _lastSeenTime = DateTime.UtcNow;
        UrlDetected?.Invoke(text);
    }

    public void Dispose()
    {
        if (_source is not null)
        {
            RemoveClipboardFormatListener(_source.Handle);
            _source.RemoveHook(WndProc);
            _source = null;
        }
    }
}
