using System.Net;
using System.Text;
using System.Text.Json;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

/// <summary>
/// Loopback-only HTTP bridge enabling Chrome/Edge extensions to forward intercepted downloads,
/// sniffed video/audio streams, cookies/referers, and page links directly to TurboDM.
/// </summary>
public sealed class BrowserBridgeServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly DownloadManager _manager;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public int Port { get; private set; }
    public bool IsListening => _listener?.IsListening == true;
    public string? LastError { get; private set; }

    public BrowserBridgeServer(DownloadManager manager)
    {
        _manager = manager;
    }

    public void Start(int port)
    {
        Stop();
        Port = port;
        LastError = null;

        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();

            _cts = new CancellationTokenSource();
            _listenTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
            DiagnosticLogger.Log("Bridge", $"Tarayıcı köprüsü dinlemede: http://127.0.0.1:{port}/");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            DiagnosticLogger.LogException("Bridge", ex, context: $"Port {port} dinleme hatası");
            try { _listener?.Close(); } catch { }
            _listener = null;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            HttpListenerContext? ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx), CancellationToken.None);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;

        try
        {
            // Restrict strictly to local loopback requests
            if (req.RemoteEndPoint?.Address is { } addr && !IPAddress.IsLoopback(addr))
            {
                resp.StatusCode = (int)HttpStatusCode.Forbidden;
                resp.Close();
                return;
            }

            resp.AddHeader("Access-Control-Allow-Origin", "*");
            resp.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            resp.AddHeader("Access-Control-Allow-Headers", "Content-Type");

            if (req.HttpMethod.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = (int)HttpStatusCode.NoContent;
                resp.Close();
                return;
            }

            var path = req.Url?.AbsolutePath.TrimEnd('/') ?? string.Empty;

            if (req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                path.Equals("/api/ping", StringComparison.OrdinalIgnoreCase))
            {
                var (active, speed) = _manager.GetLiveStats();
                await WriteJsonAsync(resp, HttpStatusCode.OK, new
                {
                    app = "TurboDM",
                    version = "1.2.3",
                    status = "ok",
                    activeCount = active,
                    totalSpeedBps = speed,
                    totalSpeedFormatted = CategoryClassifier.FormatSpeed(speed)
                }).ConfigureAwait(false);
                return;
            }

            if (req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                path.Equals("/api/status", StringComparison.OrdinalIgnoreCase))
            {
                var items = _manager.GetItemsSnapshot()
                    .Take(12)
                    .Select(i => new
                    {
                        i.Id,
                        i.FileName,
                        status = LocalizationService.StatusName(i.Status),
                        statusKey = i.Status.ToString(),
                        progressPercent = Math.Round(i.ProgressPercent, 1),
                        speedFormatted = CategoryClassifier.FormatSpeed(i.SpeedBytesPerSec),
                        totalFormatted = CategoryClassifier.FormatBytes(i.TotalBytes)
                    });

                var (active, speed) = _manager.GetLiveStats();
                await WriteJsonAsync(resp, HttpStatusCode.OK, new
                {
                    activeCount = active,
                    totalSpeedFormatted = CategoryClassifier.FormatSpeed(speed),
                    items
                }).ConfigureAwait(false);
                return;
            }

            if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                path.Equals("/api/download", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var dto = JsonSerializer.Deserialize<ExternalDownloadRequest>(body, JsonOpts);

                if (dto is null || string.IsNullOrWhiteSpace(dto.Url) ||
                    !Uri.TryCreate(dto.Url, UriKind.Absolute, out var u) ||
                    (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                {
                    DiagnosticLogger.Log("Bridge", $"Geçersiz /api/download URL reddedildi: '{dto?.Url ?? "<null>"}'");
                    await WriteJsonAsync(resp, HttpStatusCode.BadRequest, new { ok = false, error = "Invalid URL" }).ConfigureAwait(false);
                    return;
                }

                DiagnosticLogger.Log("Bridge",
                    $"/api/download | Url={dto.Url} | Video={dto.IsVideoPage} | AudioOnly={dto.AudioOnly} | " +
                    $"Quality={dto.PreferredQuality ?? "-"} | FileName={dto.FileName ?? "-"} | Title={dto.SourceTitle ?? "-"} | " +
                    $"AutoStart={dto.AutoStart} | Cookie={DiagnosticLogger.DescribeCookie(dto.Cookie)}");

                _manager.RaiseExternalDownloadRequest(dto);
                await WriteJsonAsync(resp, HttpStatusCode.Accepted, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                path.Equals("/api/grab", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var dto = JsonSerializer.Deserialize<ExternalGrabRequest>(body, JsonOpts);

                if (dto is null || dto.Links.Count == 0)
                {
                    await WriteJsonAsync(resp, HttpStatusCode.BadRequest, new { ok = false, error = "No links" }).ConfigureAwait(false);
                    return;
                }

                _manager.RaiseExternalGrabRequest(dto);
                await WriteJsonAsync(resp, HttpStatusCode.Accepted, new { ok = true, count = dto.Links.Count }).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(resp, HttpStatusCode.NotFound, new { ok = false, error = "Not found" }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogException("Bridge", ex, context: $"{req.HttpMethod} {req.Url?.AbsolutePath}");
            try
            {
                await WriteJsonAsync(resp, HttpStatusCode.InternalServerError, new { ok = false, error = ex.Message }).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, HttpStatusCode code, object payload)
    {
        resp.StatusCode = (int)code;
        resp.ContentType = "application/json; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        resp.Close();
    }

    public async ValueTask DisposeAsync()
    {
        Stop();
        if (_listenTask is not null)
        {
            try { await _listenTask.ConfigureAwait(false); } catch { }
        }
    }
}
