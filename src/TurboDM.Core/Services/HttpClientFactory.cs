using System.Net;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public static class HttpClientFactory
{
    public static HttpClient Create(AppSettings settings, TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 12,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(Math.Clamp(settings.ConnectTimeoutSeconds, 5, 120)),
            MaxConnectionsPerServer = 64,
            UseCookies = false
        };

        switch (settings.ProxyMode)
        {
            case ProxyMode.None:
                handler.UseProxy = false;
                break;
            case ProxyMode.Manual when !string.IsNullOrWhiteSpace(settings.ProxyHost):
                handler.UseProxy = true;
                var proxy = new WebProxy(settings.ProxyHost.Trim(), settings.ProxyPort);
                if (!string.IsNullOrWhiteSpace(settings.ProxyUsername))
                    proxy.Credentials = new NetworkCredential(settings.ProxyUsername, settings.ProxyPassword ?? string.Empty);
                handler.Proxy = proxy;
                break;
            default:
                handler.UseProxy = true;
                break;
        }

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout ?? TimeSpan.FromMinutes(30)
        };
    }

    public static void ApplyItemHeaders(HttpRequestMessage request, DownloadItem item, AppSettings settings)
    {
        var ua = !string.IsNullOrWhiteSpace(item.UserAgent) ? item.UserAgent : settings.CustomUserAgent;
        if (!string.IsNullOrWhiteSpace(ua))
            request.Headers.TryAddWithoutValidation("User-Agent", ua);

        if (!string.IsNullOrWhiteSpace(item.Referer))
            request.Headers.TryAddWithoutValidation("Referer", item.Referer);

        if (!string.IsNullOrWhiteSpace(item.CookieHeader))
            request.Headers.TryAddWithoutValidation("Cookie", item.CookieHeader);

        if (item.CustomHeaders is { Count: > 0 })
        {
            foreach (var (key, value) in item.CustomHeaders)
            {
                if (!string.IsNullOrWhiteSpace(key) &&
                    !key.Equals("Range", StringComparison.OrdinalIgnoreCase) &&
                    !key.Equals("Host", StringComparison.OrdinalIgnoreCase))
                {
                    request.Headers.TryAddWithoutValidation(key, value);
                }
            }
        }
    }
}
