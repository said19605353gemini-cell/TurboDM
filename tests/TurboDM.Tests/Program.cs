using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TurboDM.Core.Models;
using TurboDM.Core.Services;

if (args.Contains("--install-ytdlp"))
{
    var svc = new VideoSiteService();
    var path = await svc.InstallYtDlpAsync(new AppSettings(), new Progress<double>(p => Console.Write($"\r{p:0}% ")));
    Console.WriteLine($"\nInstalled={path}");
    return 0;
}

var testRoot = Path.Combine(Path.GetTempPath(), $"TurboDM_TestSuite_{Guid.NewGuid():N}");
Directory.CreateDirectory(testRoot);

int passed = 0;
int failed = 0;

async Task RunTestAsync(string name, Func<Task> body)
{
    try
    {
        Console.Write($"[RUN ] {name} ... ");
        await body();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("PASS");
        Console.ResetColor();
        passed++;
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"FAIL: {ex.Message}");
        Console.ResetColor();
        Console.WriteLine(ex);
        failed++;
    }
}

void Assert(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

int GetFreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

byte[] GenerateDeterministicBytes(int size, int seed = 42)
{
    var data = new byte[size];
    new Random(seed).NextBytes(data);
    return data;
}

string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

// Prepare test payloads
var payloadLarge = GenerateDeterministicBytes(3 * 1024 * 1024 + 137, 101); // ~3 MB
var payloadLargeHash = Sha256Hex(payloadLarge);

var payloadMedium = GenerateDeterministicBytes(1024 * 1024 + 55, 202); // ~1 MB
var payloadMediumHash = Sha256Hex(payloadMedium);

var payloadSmall = GenerateDeterministicBytes(400 * 1024, 303);
var payloadSmallHash = Sha256Hex(payloadSmall);

// Prepare HLS chunks & AES-128 key
var hlsKey = new byte[16];
new Random(77).NextBytes(hlsKey);
var hlsChunks = Enumerable.Range(0, 6).Select(i => GenerateDeterministicBytes(48 * 1024 + i * 17, 500 + i)).ToArray();
var hlsCombinedExpected = hlsChunks.SelectMany(c => c).ToArray();
var hlsExpectedHash = Sha256Hex(hlsCombinedExpected);

byte[] EncryptAes128Cbc(byte[] plain, byte[] key, int seq)
{
    var iv = new byte[16];
    iv[12] = (byte)((seq >> 24) & 0xFF);
    iv[13] = (byte)((seq >> 16) & 0xFF);
    iv[14] = (byte)((seq >> 8) & 0xFF);
    iv[15] = (byte)(seq & 0xFF);
    using var aes = Aes.Create();
    aes.Key = key;
    aes.IV = iv;
    aes.Mode = CipherMode.CBC;
    aes.Padding = PaddingMode.PKCS7;
    using var enc = aes.CreateEncryptor();
    return enc.TransformFinalBlock(plain, 0, plain.Length);
}

// Start embedded HTTP test server
int serverPort = GetFreePort();
using var server = new HttpListener();
server.Prefixes.Add($"http://127.0.0.1:{serverPort}/");
server.Start();

using var serverCts = new CancellationTokenSource();
var serverTask = Task.Run(async () =>
{
    while (!serverCts.IsCancellationRequested)
    {
        HttpListenerContext ctx;
        try { ctx = await server.GetContextAsync(); }
        catch { break; }

        _ = Task.Run(async () =>
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            try
            {
                var path = req.Url?.AbsolutePath ?? "/";

                if (path is "/large.bin" or "/large_slow.bin" or "/renewed.bin" or "/expired.bin")
                {
                    var data = path is "/large.bin" or "/large_slow.bin" ? payloadLarge : payloadMedium;
                    resp.AddHeader("Accept-Ranges", "bytes");
                    resp.ContentType = "application/octet-stream";
                    resp.AddHeader("Content-Disposition", $"attachment; filename=\"{path.TrimStart('/')}\"");

                    if (req.HttpMethod == "HEAD")
                    {
                        resp.ContentLength64 = data.Length;
                        resp.StatusCode = 200;
                        resp.Close();
                        return;
                    }

                    var rangeHdr = req.Headers["Range"];
                    if (!string.IsNullOrEmpty(rangeHdr) && rangeHdr.StartsWith("bytes="))
                    {
                        var parts = rangeHdr[6..].Split('-');
                        long start = long.Parse(parts[0]);
                        long end = parts.Length > 1 && !string.IsNullOrEmpty(parts[1]) ? long.Parse(parts[1]) : data.Length - 1;
                        end = Math.Min(end, data.Length - 1);
                        int len = (int)(end - start + 1);

                        resp.StatusCode = 206;
                        resp.AddHeader("Content-Range", $"bytes {start}-{end}/{data.Length}");
                        resp.ContentLength64 = len;

                        // Throttle slightly on /expired.bin and /large_slow.bin so pause tests catch mid-flight bytes cleanly
                        if (path is "/expired.bin" or "/large_slow.bin")
                        {
                            int sent = 0;
                            while (sent < len)
                            {
                                int chunk = Math.Min(16384, len - sent);
                                await resp.OutputStream.WriteAsync(data.AsMemory((int)start + sent, chunk));
                                await resp.OutputStream.FlushAsync();
                                sent += chunk;
                                await Task.Delay(25);
                            }
                        }
                        else
                        {
                            await resp.OutputStream.WriteAsync(data.AsMemory((int)start, len));
                        }
                        resp.Close();
                        return;
                    }

                    resp.StatusCode = 200;
                    resp.ContentLength64 = data.Length;
                    await resp.OutputStream.WriteAsync(data);
                    resp.Close();
                    return;
                }

                if (path == "/no-range.bin")
                {
                    resp.ContentType = "application/octet-stream";
                    if (req.HttpMethod == "HEAD")
                    {
                        resp.StatusCode = 405;
                        resp.Close();
                        return;
                    }
                    resp.StatusCode = 200;
                    resp.SendChunked = true;
                    await resp.OutputStream.WriteAsync(payloadSmall);
                    resp.Close();
                    return;
                }

                if (path == "/slow.bin")
                {
                    resp.AddHeader("Accept-Ranges", "bytes");
                    resp.ContentType = "application/octet-stream";
                    if (req.HttpMethod == "HEAD")
                    {
                        resp.ContentLength64 = payloadSmall.Length;
                        resp.StatusCode = 200;
                        resp.Close();
                        return;
                    }
                    var rangeHdr = req.Headers["Range"];
                    if (!string.IsNullOrEmpty(rangeHdr) && rangeHdr.StartsWith("bytes="))
                    {
                        var parts = rangeHdr[6..].Split('-');
                        long start = long.Parse(parts[0]);
                        long end = parts.Length > 1 && !string.IsNullOrEmpty(parts[1]) ? long.Parse(parts[1]) : payloadSmall.Length - 1;
                        end = Math.Min(end, payloadSmall.Length - 1);
                        int len = (int)(end - start + 1);
                        resp.StatusCode = 206;
                        resp.AddHeader("Content-Range", $"bytes {start}-{end}/{payloadSmall.Length}");
                        resp.ContentLength64 = len;
                        await resp.OutputStream.WriteAsync(payloadSmall.AsMemory((int)start, len));
                        resp.Close();
                        return;
                    }
                    resp.StatusCode = 200;
                    resp.ContentLength64 = payloadSmall.Length;
                    await resp.OutputStream.WriteAsync(payloadSmall);
                    resp.Close();
                    return;
                }

                if (path == "/master.m3u8")
                {
                    var m3u = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2500000,RESOLUTION=1920x1080\n/media.m3u8\n";
                    var b = Encoding.UTF8.GetBytes(m3u);
                    resp.ContentType = "application/vnd.apple.mpegurl";
                    resp.ContentLength64 = b.Length;
                    await resp.OutputStream.WriteAsync(b);
                    resp.Close();
                    return;
                }

                if (path == "/media.m3u8")
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("#EXTM3U");
                    sb.AppendLine("#EXT-X-MEDIA-SEQUENCE:10");
                    sb.AppendLine("#EXT-X-KEY:METHOD=AES-128,URI=\"/hls.key\"");
                    for (int i = 0; i < hlsChunks.Length; i++)
                    {
                        sb.AppendLine("#EXTINF:2.0,");
                        sb.AppendLine($"/seg_{i}.ts");
                    }
                    sb.AppendLine("#EXT-X-ENDLIST");
                    var b = Encoding.UTF8.GetBytes(sb.ToString());
                    resp.ContentType = "application/vnd.apple.mpegurl";
                    resp.ContentLength64 = b.Length;
                    await resp.OutputStream.WriteAsync(b);
                    resp.Close();
                    return;
                }

                if (path == "/hls.key")
                {
                    resp.ContentLength64 = hlsKey.Length;
                    await resp.OutputStream.WriteAsync(hlsKey);
                    resp.Close();
                    return;
                }

                if (path.StartsWith("/seg_") && path.EndsWith(".ts"))
                {
                    int idx = int.Parse(path.Replace("/seg_", "").Replace(".ts", ""));
                    var enc = EncryptAes128Cbc(hlsChunks[idx], hlsKey, 10 + idx);
                    resp.ContentLength64 = enc.Length;
                    await resp.OutputStream.WriteAsync(enc);
                    resp.Close();
                    return;
                }

                if (path == "/grab-page.html")
                {
                    var html = """
                        <html><body>
                        <a href="/files/movie.mp4">Movie</a>
                        <a href="/files/archive.zip">Archive</a>
                        <a href="/docs/manual.pdf">PDF</a>
                        <video><source src="/media/trailer.webm"/></video>
                        <img src="/img/cover.png"/>
                        </body></html>
                        """;
                    var b = Encoding.UTF8.GetBytes(html);
                    resp.ContentType = "text/html";
                    resp.ContentLength64 = b.Length;
                    await resp.OutputStream.WriteAsync(b);
                    resp.Close();
                    return;
                }

                resp.StatusCode = 404;
                resp.Close();
            }
            catch
            {
                try { resp.Close(); } catch { }
            }
        });
    }
});

AppSettings CreateTestSettings(string subDir)
{
    var dir = Path.Combine(testRoot, subDir);
    return new AppSettings
    {
        DefaultSaveDirectory = Path.Combine(dir, "Downloads"),
        TempDirectory = Path.Combine(dir, "Temp"),
        UseCategorySubfolders = false,
        MaxConnectionsPerDownload = 8,
        MaxRetries = 2
    };
}

await RunTestAsync("1. Multi-segment download & dynamic splitting integrity", async () =>
{
    var settings = CreateTestSettings("t1");
    var engine = new SegmentedDownloadEngine();
    var item = new DownloadItem
    {
        Url = $"http://127.0.0.1:{serverPort}/large.bin",
        FileName = "large.bin",
        SaveDirectory = settings.DefaultSaveDirectory,
        MaxConnections = 8
    };

    await engine.DownloadAsync(item, settings, new SpeedThrottler(), new SpeedThrottler(), null, CancellationToken.None);
    Assert(item.Status == DownloadStatus.Completed, $"Expected Completed, got {item.Status}: {item.ErrorMessage}");
    Assert(item.Segments.Count >= 8, $"Expected >= 8 segments, got {item.Segments.Count}");
    Assert(item.TotalBytes == payloadLarge.Length, $"Size mismatch: {item.TotalBytes} vs {payloadLarge.Length}");
    Assert(item.Sha256 == payloadLargeHash, "SHA-256 mismatch!");
    var diskBytes = await File.ReadAllBytesAsync(item.DestinationPath);
    Assert(Sha256Hex(diskBytes) == payloadLargeHash, "Disk SHA-256 mismatch!");
});

await RunTestAsync("2. Pause mid-flight & resume persistence integrity", async () =>
{
    var settings = CreateTestSettings("t2");
    var engine = new SegmentedDownloadEngine();
    var item = new DownloadItem
    {
        Url = $"http://127.0.0.1:{serverPort}/expired.bin",
        FileName = "resumable.bin",
        SaveDirectory = settings.DefaultSaveDirectory,
        MaxConnections = 4
    };

    using var pauseCts = new CancellationTokenSource();
    var dlTask = engine.DownloadAsync(item, settings, new SpeedThrottler(), new SpeedThrottler(), updated =>
    {
        if (updated.Status == DownloadStatus.Downloading && updated.DownloadedBytes > 64 * 1024)
            pauseCts.Cancel();
    }, pauseCts.Token);

    await dlTask;
    Assert(item.Status == DownloadStatus.Paused, $"Expected Paused, got {item.Status}");
    Assert(item.DownloadedBytes > 0 && item.DownloadedBytes < payloadMedium.Length, $"Expected partial bytes, got {item.DownloadedBytes}");
    Assert(File.Exists(item.TempPartPath + ".meta"), "Expected .meta file on pause!");

    // Resume in fresh engine instance AND swap URL to simulate RefreshUrl on expired link!
    item.FinalUrl = $"http://127.0.0.1:{serverPort}/renewed.bin";
    var engine2 = new SegmentedDownloadEngine();
    await engine2.DownloadAsync(item, settings, new SpeedThrottler(), new SpeedThrottler(), null, CancellationToken.None);

    Assert(item.Status == DownloadStatus.Completed, $"Expected Completed after resume, got {item.Status}: {item.ErrorMessage}");
    Assert(item.Sha256 == payloadMediumHash, "Resumed file SHA-256 mismatch!");
});

await RunTestAsync("3. Non-resumable chunked stream fallback", async () =>
{
    var settings = CreateTestSettings("t3");
    var engine = new SegmentedDownloadEngine();
    var item = new DownloadItem
    {
        Url = $"http://127.0.0.1:{serverPort}/no-range.bin",
        FileName = "no-range.bin",
        SaveDirectory = settings.DefaultSaveDirectory,
        MaxConnections = 8
    };

    await engine.DownloadAsync(item, settings, new SpeedThrottler(), new SpeedThrottler(), null, CancellationToken.None);
    Assert(item.Status == DownloadStatus.Completed, $"Expected Completed, got {item.Status}: {item.ErrorMessage}");
    Assert(!item.IsResumable, "Expected IsResumable == false");
    Assert(item.Sha256 == payloadSmallHash, "SHA-256 mismatch on non-resumable download!");
});

await RunTestAsync("4. Speed limiter throttling accuracy", async () =>
{
    var settings = CreateTestSettings("t4");
    var engine = new SegmentedDownloadEngine();
    var item = new DownloadItem
    {
        Url = $"http://127.0.0.1:{serverPort}/slow.bin",
        FileName = "slow.bin",
        SaveDirectory = settings.DefaultSaveDirectory,
        MaxConnections = 2,
        SpeedLimitBytesPerSec = 200 * 1024 // 200 KB/s on 400 KB file => ~1.5-2.2s
    };

    var sw = Stopwatch.StartNew();
    await engine.DownloadAsync(item, settings, new SpeedThrottler(), new SpeedThrottler(), null, CancellationToken.None);
    sw.Stop();

    Assert(item.Status == DownloadStatus.Completed, $"Expected Completed, got {item.Status}");
    Assert(sw.Elapsed.TotalSeconds >= 1.2, $"Expected throttled duration >= 1.2s, was {sw.Elapsed.TotalSeconds:0.00}s");
    Assert(item.Sha256 == payloadSmallHash, "SHA-256 mismatch!");
});

await RunTestAsync("5. HLS (.m3u8) Master + AES-128 encrypted segments download", async () =>
{
    var settings = CreateTestSettings("t5");
    var hlsEngine = new HlsDownloadEngine();
    var item = new DownloadItem
    {
        Url = $"http://127.0.0.1:{serverPort}/master.m3u8",
        FileName = "stream.ts",
        SaveDirectory = settings.DefaultSaveDirectory,
        MaxConnections = 4,
        IsHlsStream = true
    };

    await hlsEngine.DownloadAsync(item, settings, new SpeedThrottler(), new SpeedThrottler(), null, CancellationToken.None);
    Assert(item.Status == DownloadStatus.Completed, $"Expected HLS Completed, got {item.Status}: {item.ErrorMessage}");
    Assert(item.HlsTotalSegments == hlsChunks.Length, $"Expected {hlsChunks.Length} HLS segments, got {item.HlsTotalSegments}");
    var diskBytes = await File.ReadAllBytesAsync(item.DestinationPath);
    Assert(Sha256Hex(diskBytes) == hlsExpectedHash, "Decrypted HLS output SHA-256 mismatch!");
});

await RunTestAsync("6. Batch URL wildcard pattern expansion", async () =>
{
    var list1 = BatchUrlExpander.ExpandPattern("https://ex.com/ep_[01-05].mp4");
    Assert(list1.Count == 5 && list1[0] == "https://ex.com/ep_01.mp4" && list1[4] == "https://ex.com/ep_05.mp4", "Numeric zero-pad failed");

    var list2 = BatchUrlExpander.ExpandPattern("https://ex.com/part_[1-7:2]_[a-b].zip");
    Assert(list2.Count == 8, $"Expected 8 items (4 nums x 2 chars), got {list2.Count}");
    await Task.CompletedTask;
});

await RunTestAsync("7. Site Grabber link extraction & preset filtering", async () =>
{
    var settings = CreateTestSettings("t7");
    var grabber = new SiteGrabberService();
    var videos = await grabber.GrabAsync($"http://127.0.0.1:{serverPort}/grab-page.html", settings, GrabberFilterPreset.Video);
    Assert(videos.Count == 2, $"Expected 2 videos, got {videos.Count}");

    var all = await grabber.GrabAsync($"http://127.0.0.1:{serverPort}/grab-page.html", settings, GrabberFilterPreset.All);
    Assert(all.Count == 5, $"Expected 5 total links, got {all.Count}");
});

await RunTestAsync("8. DownloadManager Queue Concurrency & BrowserBridgeServer API", async () =>
{
    var dataDir = Path.Combine(testRoot, "dm_data");
    await using var manager = new DownloadManager(dataDir);
    var s = manager.Settings;
    s.DefaultSaveDirectory = Path.Combine(testRoot, "dm_downloads");
    s.TempDirectory = Path.Combine(testRoot, "dm_temp");
    s.UseCategorySubfolders = false;
    manager.UpdateSettings(s);

    int bridgePort = GetFreePort();
    await using var bridge = new BrowserBridgeServer(manager);
    bridge.Start(bridgePort);
    Assert(bridge.IsListening, $"Bridge failed to start: {bridge.LastError}");

    ExternalDownloadRequest? capturedExt = null;
    manager.ExternalDownloadRequested += req => capturedExt = req;

    using var http = new HttpClient();
    var pingJson = await http.GetStringAsync($"http://127.0.0.1:{bridgePort}/api/ping");
    Assert(pingJson.Contains("TurboDM"), "Bridge /api/ping invalid");

    var reqPayload = new StringContent(
        JsonSerializer.Serialize(new { url = $"http://127.0.0.1:{serverPort}/large.bin", fileName = "via_ext.bin", referer = "https://example.com" }),
        Encoding.UTF8, "application/json");
    var postResp = await http.PostAsync($"http://127.0.0.1:{bridgePort}/api/download", reqPayload);
    Assert(postResp.StatusCode == HttpStatusCode.Accepted, $"Expected 202 Accepted, got {postResp.StatusCode}");
    Assert(capturedExt?.FileName == "via_ext.bin", "ExternalDownloadRequested event not fired");

    // Enqueue 3 items into a max-2 concurrent queue and start queue
    var q = manager.CreateQueue("TestQueue", maxConcurrent: 2);
    var d1 = manager.AddDownload($"http://127.0.0.1:{serverPort}/slow.bin", "q1.bin", queueId: q.Id, startImmediately: false);
    var d2 = manager.AddDownload($"http://127.0.0.1:{serverPort}/slow.bin", "q2.bin", queueId: q.Id, startImmediately: false);
    var d3 = manager.AddDownload($"http://127.0.0.1:{serverPort}/slow.bin", "q3.bin", queueId: q.Id, startImmediately: false);
    manager.StartQueue(q.Id);

    var deadline = DateTime.UtcNow.AddSeconds(15);
    while (DateTime.UtcNow < deadline &&
           (d1.Status != DownloadStatus.Completed || d2.Status != DownloadStatus.Completed || d3.Status != DownloadStatus.Completed))
    {
        await Task.Delay(100);
    }

    Assert(d1.Status == DownloadStatus.Completed && d2.Status == DownloadStatus.Completed && d3.Status == DownloadStatus.Completed,
        $"Queue items did not complete: {d1.Status}, {d2.Status}, {d3.Status}");
});

await RunTestAsync("9. VideoSiteService URL detection, metadata parsing & progress parsing", async () =>
{
    Assert(VideoSiteService.IsKnownVideoSiteUrl("https://www.youtube.com/watch?v=dQw4w9WgXcQ"), "YouTube watch should match");
    Assert(VideoSiteService.IsKnownVideoSiteUrl("https://youtu.be/dQw4w9WgXcQ"), "youtu.be should match");
    Assert(VideoSiteService.IsKnownVideoSiteUrl("https://www.youtube.com/shorts/abc123"), "YouTube shorts should match");
    Assert(VideoSiteService.IsKnownVideoSiteUrl("https://www.tiktok.com/@user/video/123"), "TikTok should match");
    Assert(!VideoSiteService.IsKnownVideoSiteUrl("https://example.com/archive.zip"), "Direct zip should not match");

    var sampleJson = """
        {
          "title": "Sample YouTube Video",
          "formats": [
            { "format_id": "140", "ext": "m4a", "vcodec": "none", "acodec": "mp4a.40.2", "filesize": 3500000 },
            { "format_id": "18", "ext": "mp4", "height": 360, "vcodec": "avc1", "acodec": "mp4a", "filesize": 12000000 },
            { "format_id": "136", "ext": "mp4", "height": 720, "vcodec": "avc1", "acodec": "none", "filesize": 28000000 },
            { "format_id": "137", "ext": "mp4", "height": 1080, "vcodec": "avc1", "acodec": "none", "filesize": 62000000 }
          ]
        }
        """;

    var probe = new UrlProbeResult();
    VideoSiteService.ParseYtDlpMetadataJson(sampleJson, hasFfmpeg: true, probe);
    Assert(probe.VideoTitle == "Sample YouTube Video", "Title mismatch");
    Assert(probe.FileName == "Sample YouTube Video.mp4", $"Unexpected filename: {probe.FileName}");
    Assert(probe.VideoFormats.Any(f => f.Resolution == "1080p"), "1080p option missing");
    Assert(probe.VideoFormats.Any(f => f.FormatSelector == "__AUDIO_MP3__"), "MP3 option missing");

    var probeNoFfmpeg = new UrlProbeResult();
    VideoSiteService.ParseYtDlpMetadataJson(sampleJson, hasFfmpeg: false, probeNoFfmpeg);
    Assert(probeNoFfmpeg.VideoFormats.Any(f => f.Height == 1080), "1080p should remain visible even before FFmpeg install");
    Assert(probeNoFfmpeg.VideoFormats.Any(f => f.Height == 720), "720p should remain visible even before FFmpeg install");
    Assert(probeNoFfmpeg.VideoFormats.Any(f => f.Height == 360), "360p option missing");
    Assert(probeNoFfmpeg.VideoFormats.Any(f => f.FormatSelector == "__AUDIO_MP3__"), "MP3 should remain visible even before FFmpeg install");

    var presets = VideoSiteService.CreateStandardPresets();
    Assert(presets.Any(p => p.Height == 720) && presets.Any(p => p.Height == 360) && presets.Any(p => p.FormatSelector == "__AUDIO_MP3__"),
        "Standard presets missing 720p/360p/MP3");

    var dl = new DownloadItem { Segments = [new SegmentInfo { Index = 0 }] };
    Assert(VideoSiteDownloadEngine.ParseProgressLine("[download]  42.5% of ~ 100.00MiB at    5.00MiB/s ETA 00:11", dl), "Progress line parse failed");
    Assert(dl.TotalBytes > 100_000_000 && dl.DownloadedBytes > 40_000_000 && dl.SpeedBytesPerSec > 5_000_000, "Parsed metrics out of range");
    Assert(VideoSiteDownloadEngine.ParseProgressLine("[Merger] Merging formats into \"video.mp4\"", dl), "Merger line parse failed");
    Assert(dl.Status == DownloadStatus.Merging, "Status should transition to Merging");
    await Task.CompletedTask;
});

await RunTestAsync("10. VideoSiteDownloadEngine end-to-end process execution & Bridge isVideoPage", async () =>
{
    var dir = Path.Combine(testRoot, "t10");
    Directory.CreateDirectory(dir);
    var fakeVideoBytes = GenerateDeterministicBytes(128 * 1024, 909);
    var fakeVideoHash = Sha256Hex(fakeVideoBytes);
    var sourceVideoFile = Path.Combine(dir, "source.mp4");
    await File.WriteAllBytesAsync(sourceVideoFile, fakeVideoBytes);

    // Create a cross-invokable .cmd shim mimicking yt-dlp CLI output & output template (-o path)
    var shimPath = Path.Combine(dir, "mock-yt-dlp.cmd");
    var shimContent = $"""
        @echo off
        setlocal enabledelayedexpansion
        set "OUT="
        :loop
        if "%~1"=="" goto done
        if "%~1"=="-o" (
            set "OUT=%~2"
            shift
        )
        shift
        goto loop
        :done
        set "DEST=!OUT:%%(ext)s=mp4!"
        echo [download]  50.0%% of 128.00KiB at 64.00KiB/s ETA 00:01
        echo [download] 100.0%% of 128.00KiB at 64.00KiB/s ETA 00:00
        copy /Y "{sourceVideoFile}" "!DEST!" >nul
        exit /b 0
        """;
    await File.WriteAllTextAsync(shimPath, shimContent, Encoding.ASCII);

    var settings = CreateTestSettings("t10_dl");
    settings.CustomYtDlpPath = shimPath;

    var engine = new VideoSiteDownloadEngine();
    var item = new DownloadItem
    {
        Url = "https://www.youtube.com/watch?v=test12345",
        FileName = "Test Video.mp4",
        SaveDirectory = settings.DefaultSaveDirectory,
        IsVideoPage = true
    };

    await engine.DownloadAsync(item, settings, new SpeedThrottler(), new SpeedThrottler(), null, CancellationToken.None);
    Assert(item.Status == DownloadStatus.Completed, $"Expected Completed, got {item.Status}: {item.ErrorMessage}");
    Assert(item.Sha256 == fakeVideoHash, "Video output SHA-256 mismatch!");

    // Verify BrowserBridgeServer accepts isVideoPage & audioOnly flags
    await using var dm = new DownloadManager(Path.Combine(dir, "dm"));
    int port = GetFreePort();
    await using var bridge = new BrowserBridgeServer(dm);
    bridge.Start(port);
    ExternalDownloadRequest? gotReq = null;
    dm.ExternalDownloadRequested += r => gotReq = r;

    using var http = new HttpClient();
    var body = new StringContent(
        JsonSerializer.Serialize(new { url = "https://www.youtube.com/watch?v=xyz", isVideoPage = true, audioOnly = true, preferredQuality = "mp3" }),
        Encoding.UTF8, "application/json");
    var resp = await http.PostAsync($"http://127.0.0.1:{port}/api/download", body);
    Assert(resp.StatusCode == HttpStatusCode.Accepted, "Bridge did not accept video page request");
    Assert(gotReq is { IsVideoPage: true, AudioOnly: true, PreferredQuality: "mp3" }, "Video flags / quality were not preserved by bridge");
});

await RunTestAsync("11. Pause download, raise connections from 4 to 16, and resume integrity", async () =>
{
    var dir = Path.Combine(testRoot, "t11");
    await using var dm = new DownloadManager(dir);
    var s = dm.Settings;
    s.DefaultSaveDirectory = Path.Combine(dir, "Downloads");
    s.TempDirectory = Path.Combine(dir, "Temp");
    s.UseCategorySubfolders = false;
    dm.UpdateSettings(s);

    var item = dm.AddDownload($"http://127.0.0.1:{serverPort}/large_slow.bin", "boost_conn.bin", maxConnections: 4, startImmediately: false);
    dm.SetItemSpeedLimit(item.Id, 256 * 1024); // Cap initial speed so >= 2.8 MB remains after pause
    var pausedTcs = new TaskCompletionSource();
    bool pauseOnce = false;
    dm.DownloadUpdated += upd =>
    {
        if (upd.Id == item.Id && !pauseOnce && upd.Status == DownloadStatus.Downloading && upd.DownloadedBytes >= 64 * 1024)
        {
            pauseOnce = true;
            dm.PauseDownload(item.Id);
        }
        if (upd.Id == item.Id && pauseOnce && upd.Status == DownloadStatus.Paused && upd.DownloadedBytes >= 64 * 1024)
            pausedTcs.TrySetResult();
    };

    dm.StartDownload(item.Id);
    await Task.WhenAny(pausedTcs.Task, Task.Delay(10000));
    Assert(item.Status == DownloadStatus.Paused, $"Expected Paused, got {item.Status}");

    // Cannot change while active; CAN change while paused (4 -> 16)
    Assert(dm.UpdateItemMaxConnections(item.Id, 16), "Failed to update MaxConnections while paused");
    Assert(item.MaxConnections == 16, "MaxConnections not updated to 16");
    dm.SetItemSpeedLimit(item.Id, 0);

    item.FinalUrl = $"http://127.0.0.1:{serverPort}/large.bin";
    var doneTcs = new TaskCompletionSource();
    dm.DownloadCompleted += c => { if (c.Id == item.Id) doneTcs.TrySetResult(); };
    dm.StartDownload(item.Id);

    await Task.WhenAny(doneTcs.Task, Task.Delay(15000));
    Assert(item.Status == DownloadStatus.Completed, $"Expected Completed, got {item.Status}: {item.ErrorMessage}");
    Assert(item.Segments.Count >= 16, $"Expected >= 16 segments after boosting from 4 to 16, got {item.Segments.Count}");
    Assert(item.Sha256 == payloadLargeHash, "SHA-256 mismatch after connection boost resume!");
});

await RunTestAsync("12. Video cookie/JS-runtime safety, generic title detection, and FFmpeg-free selector adaptation", async () =>
{
    Assert(!VideoSiteService.ShouldSendCookiesFirst("https://www.youtube.com/watch?v=Y2fM3Zhnuho", "SID=abc", jsRuntimeSpec: null),
        "YouTube without JS runtime must NOT send Cookie on first attempt");
    Assert(VideoSiteService.ShouldSendCookiesFirst("https://www.youtube.com/watch?v=Y2fM3Zhnuho", "SID=abc", jsRuntimeSpec: "node:node.exe"),
        "YouTube with JS runtime may try Cookie on first attempt");
    Assert(VideoSiteService.ShouldSendCookiesFirst("https://vimeo.com/12345", "SID=abc", jsRuntimeSpec: null),
        "Non-YouTube sites keep Cookie");

    Assert(VideoSiteDownloadEngine.IsGenericVideoFileName("watch"), "watch should be detected as generic filename");
    Assert(VideoSiteDownloadEngine.IsGenericVideoFileName("watch.mp4"), "watch.mp4 should be detected as generic filename");
    Assert(!VideoSiteDownloadEngine.IsGenericVideoFileName("Rimuru AMV.mp4"), "Real title should not be marked generic");

    var adaptedNoFf = VideoSiteDownloadEngine.AdaptFormatSelector(
        "bestvideo[height<=720][vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[height<=720]+bestaudio/best[height<=720]",
        audioOnly: false,
        hasFfmpeg: false);
    Assert(!adaptedNoFf.Contains('+') && adaptedNoFf.Contains("[height<=720]"), $"Unexpected no-ffmpeg selector: {adaptedNoFf}");

    var adaptedWithFf = VideoSiteDownloadEngine.AdaptFormatSelector(
        "bestvideo[height<=720][vcodec^=avc1]+bestaudio[ext=m4a]",
        audioOnly: false,
        hasFfmpeg: true);
    Assert(adaptedWithFf.Contains('+'), $"Expected merge selector when FFmpeg present, got {adaptedWithFf}");

    await Task.CompletedTask;
});

await RunTestAsync("13. DiagnosticLogger sanitization, trace logging & automatic failure dump generation", async () =>
{
    var diagBase = Path.Combine(testRoot, "diag_base");
    DiagnosticLogger.ConfigureBaseDirectory(diagBase);
    try
    {
        var masked = DiagnosticLogger.SanitizeCommandArgs(["--add-header", "Cookie:SID=secret_val; HSID=topsecret", "https://example.com/video"]);
        Assert(!masked.Contains("secret_val") && masked.Contains("Cookie:<REDACTED len=30>"), $"Cookie was not sanitized properly: {masked}");
        Assert(masked.Contains("https://example.com/video"), $"URL missing in masked args: {masked}");

        var dir = Path.Combine(testRoot, "t13");
        await using var dm = new DownloadManager(dir);
        var s = dm.Settings;
        s.DefaultSaveDirectory = Path.Combine(dir, "Downloads");
        s.TempDirectory = Path.Combine(dir, "Temp");
        s.UseCategorySubfolders = false;
        dm.UpdateSettings(s);

        var errTcs = new TaskCompletionSource();
        var item = dm.AddDownload($"http://127.0.0.1:{serverPort}/missing_file_404.bin", "broken404.bin", startImmediately: false);
        dm.DownloadUpdated += u =>
        {
            if (u.Id == item.Id && u.Status == DownloadStatus.Error)
                errTcs.TrySetResult();
        };

        dm.StartDownload(item.Id);
        await Task.WhenAny(errTcs.Task, Task.Delay(8000));
        // Small grace period for finally dump write before assertion
        for (int i = 0; i < 20 && string.IsNullOrEmpty(item.LastDumpPath); i++)
            await Task.Delay(50);

        Assert(item.Status == DownloadStatus.Error, $"Expected Error, got {item.Status}");
        Assert(!string.IsNullOrWhiteSpace(item.LastDumpPath) && File.Exists(item.LastDumpPath), "Failure dump file was not written on download error");
        Assert(File.Exists(DiagnosticLogger.LastFailureDumpPath), "last-failure-dump.txt missing");
        Assert(File.Exists(DiagnosticLogger.CurrentLogFilePath), "Daily log file missing");

        var dumpText = await File.ReadAllTextAsync(item.LastDumpPath!);
        Assert(dumpText.Contains("TURBODM PINPOINT HATA"), "Dump header missing");
        Assert(dumpText.Contains("HTTP 404"), $"Expected HTTP 404 in trace dump:\n{dumpText}");
        Assert(dumpText.Contains("[Manager]"), "Manager trace entries missing in dump");
    }
    finally
    {
        DiagnosticLogger.ConfigureBaseDirectory(null);
    }
});

await RunTestAsync("14. Live mid-download connection scale UP (2 -> 12) and scale DOWN (12 -> 2) with full integrity", async () =>
{
    var dir = Path.Combine(testRoot, "t14");
    await using var dm = new DownloadManager(dir);
    var s = dm.Settings;
    s.DefaultSaveDirectory = Path.Combine(dir, "Downloads");
    s.TempDirectory = Path.Combine(dir, "Temp");
    s.UseCategorySubfolders = false;
    dm.UpdateSettings(s);

    var item = dm.AddDownload($"http://127.0.0.1:{serverPort}/large_slow.bin", "live_scale.bin", maxConnections: 2, startImmediately: false);
    dm.SetItemSpeedLimit(item.Id, 384 * 1024);

    var doneTcs = new TaskCompletionSource();
    dm.DownloadCompleted += c => { if (c.Id == item.Id) doneTcs.TrySetResult(); };
    dm.DownloadUpdated += upd => { if (upd.Id == item.Id && upd.Status == DownloadStatus.Error) doneTcs.TrySetResult(); };

    dm.StartDownload(item.Id);

    // 1. Wait for active downloading to begin
    for (int i = 0; i < 80 && !(item.Status == DownloadStatus.Downloading && item.DownloadedBytes >= 32 * 1024); i++)
        await Task.Delay(50);
    Assert(item.Status == DownloadStatus.Downloading, $"Expected active Downloading state, got {item.Status}");

    // 2. Scale UP live (2 -> 12) without pausing
    Assert(dm.UpdateItemMaxConnections(item.Id, 12), "Live MaxConnections scale UP rejected");
    Assert(item.MaxConnections == 12, $"Expected MaxConnections=12, got {item.MaxConnections}");

    int maxSegCount = 0;
    for (int i = 0; i < 80; i++)
    {
        try { maxSegCount = Math.Max(maxSegCount, item.Segments.Count); } catch { }
        if (maxSegCount >= 8) break;
        await Task.Delay(50);
    }
    Assert(maxSegCount >= 8, $"Expected live dynamic split >= 8 segments after scaling 2 -> 12, got {maxSegCount}");
    Assert(item.Status == DownloadStatus.Downloading, $"Expected still Downloading after scale up, got {item.Status}");

    // 3. Scale DOWN live (12 -> 2) without pausing
    Assert(dm.UpdateItemMaxConnections(item.Id, 2), "Live MaxConnections scale DOWN rejected");
    Assert(item.MaxConnections == 2, $"Expected MaxConnections=2, got {item.MaxConnections}");

    int observedActiveAfterScaleDown = int.MaxValue;
    for (int i = 0; i < 80; i++)
    {
        try
        {
            var snap = item.Segments.ToArray();
            observedActiveAfterScaleDown = snap.Count(seg => seg.Status is SegmentStatus.Downloading or SegmentStatus.Connecting);
            if (observedActiveAfterScaleDown <= 2 && item.Status == DownloadStatus.Downloading)
                break;
        }
        catch { }
        await Task.Delay(50);
    }
    Assert(observedActiveAfterScaleDown <= 2, $"Expected <= 2 active workers after live scale down, got {observedActiveAfterScaleDown}");

    // 4. Release speed limit and verify complete file integrity
    dm.SetItemSpeedLimit(item.Id, 0);
    await Task.WhenAny(doneTcs.Task, Task.Delay(20000));
    Assert(item.Status == DownloadStatus.Completed, $"Expected Completed after live scale up+down, got {item.Status}: {item.ErrorMessage}");
    Assert(item.Sha256 == payloadLargeHash, "SHA-256 mismatch after live connection scaling!");
});

await serverCts.CancelAsync();
server.Stop();
try { await serverTask; } catch { }
try { Directory.Delete(testRoot, recursive: true); } catch { }

Console.WriteLine();
Console.WriteLine($"Test Summary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
