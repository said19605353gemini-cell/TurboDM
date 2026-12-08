using System.Security.Cryptography;
using System.Text.RegularExpressions;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

/// <summary>
/// Pure C# HLS (.m3u8) multi-connection downloader supporting Master/Media playlists,
/// fMP4 init segments (#EXT-X-MAP), and AES-128 encrypted segments (#EXT-X-KEY).
/// </summary>
public sealed partial class HlsDownloadEngine
{
    private sealed record HlsSegmentEntry(
        int SequenceNumber,
        string Url,
        string? KeyUrl,
        byte[]? ExplicitIv);

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        SpeedThrottler globalThrottler,
        SpeedThrottler itemThrottler,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        item.IsHlsStream = true;
        item.IsResumable = true;
        item.ErrorMessage = null;
        item.Status = DownloadStatus.Probing;
        itemThrottler.BytesPerSecond = item.SpeedLimitBytesPerSec;
        onProgress?.Invoke(item);

        Directory.CreateDirectory(settings.TempDirectory);
        Directory.CreateDirectory(item.SaveDirectory);

        var workDir = Path.Combine(settings.TempDirectory, $"hls_{item.Id}");
        Directory.CreateDirectory(workDir);

        using var client = HttpClientFactory.Create(settings);

        try
        {
            var (mediaPlaylistUrl, playlistText) = await ResolveMediaPlaylistAsync(client, item, settings, ct).ConfigureAwait(false);
            var (initUrl, entries) = ParseMediaPlaylist(mediaPlaylistUrl, playlistText);
            DiagnosticLogger.LogItem(item, "HLS", $"Oynatma listesi çözüldü: MediaUrl={mediaPlaylistUrl} | Segments={entries.Count} | Init={!string.IsNullOrWhiteSpace(initUrl)}");

            if (entries.Count == 0)
            {
                item.Status = DownloadStatus.Error;
                item.ErrorMessage = "HLS oynatma listesinde medya parçası bulunamadı.";
                DiagnosticLogger.LogItem(item, "HLS", item.ErrorMessage);
                onProgress?.Invoke(item);
                return;
            }

            item.HlsTotalSegments = entries.Count;
            item.Status = DownloadStatus.Downloading;

            // Reuse item.Segments visually in UI so Progress Window displays HLS progress chunks!
            item.Segments = entries.Select((e, idx) => new SegmentInfo
            {
                Index = idx,
                StartByte = idx,
                EndByte = idx,
                Status = File.Exists(GetSegFilePath(workDir, idx)) ? SegmentStatus.Completed : SegmentStatus.Pending,
                DownloadedBytes = File.Exists(GetSegFilePath(workDir, idx)) ? 1 : 0
            }).ToList();

            item.HlsCompletedSegments = item.Segments.Count(s => s.Status == SegmentStatus.Completed);
            onProgress?.Invoke(item);

            byte[]? initBytes = null;
            if (!string.IsNullOrWhiteSpace(initUrl))
            {
                var initPath = Path.Combine(workDir, "init.bin");
                if (File.Exists(initPath))
                    initBytes = await File.ReadAllBytesAsync(initPath, ct).ConfigureAwait(false);
                else
                {
                    initBytes = await DownloadBytesAsync(client, initUrl, item, settings, ct).ConfigureAwait(false);
                    await File.WriteAllBytesAsync(initPath, initBytes, ct).ConfigureAwait(false);
                }
            }

            var keyCache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var keyLock = new SemaphoreSlim(1, 1);

            long totalDownloadedBytes = 0;
            // Account for already existing segments when resuming
            for (int i = 0; i < entries.Count; i++)
            {
                var p = GetSegFilePath(workDir, i);
                if (File.Exists(p))
                    totalDownloadedBytes += new FileInfo(p).Length;
            }
            Interlocked.Exchange(ref totalDownloadedBytes, totalDownloadedBytes);

            int nextIdx = 0;
            long lastBytes = totalDownloadedBytes;
            long lastTick = Environment.TickCount64;

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var workerLock = new Lock();
            int activeWorkerCount = 0;
            var allWorkersDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task RunHlsWorkerAsync()
            {
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        lock (workerLock)
                        {
                            int desired = Math.Clamp(item.MaxConnections, 1, 32);
                            if (activeWorkerCount > desired)
                            {
                                return;
                            }
                        }

                        int idx = Interlocked.Increment(ref nextIdx) - 1;
                        if (idx >= entries.Count)
                            return;

                        var segFile = GetSegFilePath(workDir, idx);
                        if (File.Exists(segFile))
                        {
                            item.Segments[idx].Status = SegmentStatus.Completed;
                            item.Segments[idx].DownloadedBytes = 1;
                            continue;
                        }

                        var entry = entries[idx];
                        item.Segments[idx].Status = SegmentStatus.Downloading;

                        byte[] data = await DownloadBytesWithRetryAsync(client, entry.Url, item, settings, ct).ConfigureAwait(false);

                        if (itemThrottler.BytesPerSecond > 0)
                            await itemThrottler.ThrottleAsync(data.Length, ct).ConfigureAwait(false);
                        if (globalThrottler.BytesPerSecond > 0)
                            await globalThrottler.ThrottleAsync(data.Length, ct).ConfigureAwait(false);

                        if (!string.IsNullOrEmpty(entry.KeyUrl))
                        {
                            byte[] aesKey;
                            await keyLock.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                if (!keyCache.TryGetValue(entry.KeyUrl, out aesKey!))
                                {
                                    aesKey = await DownloadBytesWithRetryAsync(client, entry.KeyUrl, item, settings, ct).ConfigureAwait(false);
                                    keyCache[entry.KeyUrl] = aesKey;
                                }
                            }
                            finally
                            {
                                keyLock.Release();
                            }

                            var iv = entry.ExplicitIv ?? CreateSequenceIv(entry.SequenceNumber);
                            data = DecryptAes128Cbc(data, aesKey, iv);
                        }

                        var tmpSeg = segFile + ".tmp";
                        await File.WriteAllBytesAsync(tmpSeg, data, ct).ConfigureAwait(false);
                        File.Move(tmpSeg, segFile, overwrite: true);

                        Interlocked.Add(ref totalDownloadedBytes, data.Length);
                        item.Segments[idx].DownloadedBytes = 1;
                        item.Segments[idx].Status = SegmentStatus.Completed;
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    allWorkersDone.TrySetException(ex);
                }
                finally
                {
                    bool respawnOne = false;
                    lock (workerLock)
                    {
                        activeWorkerCount--;
                        if (activeWorkerCount == 0)
                        {
                            if (!ct.IsCancellationRequested && !linkedCts.IsCancellationRequested && Volatile.Read(ref nextIdx) < entries.Count)
                                respawnOne = true;
                            else
                                allWorkersDone.TrySetResult();
                        }
                    }
                    if (respawnOne)
                        ReconcileHlsWorkers();
                }
            }

            void ReconcileHlsWorkers()
            {
                lock (workerLock)
                {
                    if (ct.IsCancellationRequested || linkedCts.IsCancellationRequested || allWorkersDone.Task.IsCompleted)
                        return;

                    int desired = Math.Clamp(item.MaxConnections, 1, 32);
                    int remainingEstimate = Math.Max(0, entries.Count - Volatile.Read(ref nextIdx));
                    int target = Math.Min(desired, Math.Max(1, remainingEstimate));
                    while (activeWorkerCount < target && Volatile.Read(ref nextIdx) < entries.Count)
                    {
                        activeWorkerCount++;
                        _ = Task.Run(RunHlsWorkerAsync, CancellationToken.None);
                    }
                }
            }

            void OnHlsConnChanged(int _) => ReconcileHlsWorkers();
            item.MaxConnectionsChanged += OnHlsConnChanged;

            var monitorTask = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(300));
                try
                {
                    while (await timer.WaitForNextTickAsync(linkedCts.Token).ConfigureAwait(false))
                    {
                        ReconcileHlsWorkers();

                        long now = Environment.TickCount64;
                        double dt = Math.Max(0.05, (now - lastTick) / 1000.0);
                        lastTick = now;

                        long curBytes = Interlocked.Read(ref totalDownloadedBytes);
                        double instSpeed = Math.Max(0, (curBytes - lastBytes) / dt);
                        lastBytes = curBytes;

                        item.DownloadedBytes = curBytes;
                        item.SpeedBytesPerSec = (item.SpeedBytesPerSec * 0.5) + (instSpeed * 0.5);
                        item.HlsCompletedSegments = item.Segments.Count(s => s.Status == SegmentStatus.Completed);
                        onProgress?.Invoke(item);
                    }
                }
                catch (OperationCanceledException) { }
            }, CancellationToken.None);

            try
            {
                ReconcileHlsWorkers();
                await allWorkersDone.Task.ConfigureAwait(false);
            }
            finally
            {
                item.MaxConnectionsChanged -= OnHlsConnChanged;
                await linkedCts.CancelAsync().ConfigureAwait(false);
                try { await monitorTask.ConfigureAwait(false); } catch { }
            }

            if (ct.IsCancellationRequested)
            {
                item.Status = DownloadStatus.Paused;
                item.SpeedBytesPerSec = 0;
                onProgress?.Invoke(item);
                return;
            }

            // Merge segments sequentially into destination
            item.Status = DownloadStatus.Merging;
            item.SpeedBytesPerSec = 0;
            onProgress?.Invoke(item);

            if (!string.IsNullOrWhiteSpace(initUrl) && Path.GetExtension(item.FileName).Equals(".ts", StringComparison.OrdinalIgnoreCase))
                item.FileName = Path.GetFileNameWithoutExtension(item.FileName) + ".mp4";

            var destPath = CategoryClassifier.ResolveUniquePath(item.SaveDirectory, item.FileName, settings.DuplicateRule);
            item.FileName = Path.GetFileName(destPath);

            await using (var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true))
            {
                if (initBytes is not null)
                    await outStream.WriteAsync(initBytes, ct).ConfigureAwait(false);

                for (int i = 0; i < entries.Count; i++)
                {
                    await using var inStream = File.OpenRead(GetSegFilePath(workDir, i));
                    await inStream.CopyToAsync(outStream, 256 * 1024, ct).ConfigureAwait(false);
                }
            }

            item.TotalBytes = new FileInfo(destPath).Length;
            item.DownloadedBytes = item.TotalBytes;
            item.HlsCompletedSegments = entries.Count;
            item.Status = DownloadStatus.Completed;
            item.CompletedAt = DateTime.Now;
            item.SpeedBytesPerSec = 0;

            try { Directory.Delete(workDir, recursive: true); } catch { }
            onProgress?.Invoke(item);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            item.Status = DownloadStatus.Paused;
            item.SpeedBytesPerSec = 0;
            onProgress?.Invoke(item);
        }
        catch (Exception ex)
        {
            item.Status = DownloadStatus.Error;
            item.SpeedBytesPerSec = 0;
            item.ErrorMessage = ex.Message;
            DiagnosticLogger.LogException("HLS", ex, item, "HLS indirme hatası");
            onProgress?.Invoke(item);
        }
    }

    private static async Task<(string Url, string Text)> ResolveMediaPlaylistAsync(
        HttpClient client,
        DownloadItem item,
        AppSettings settings,
        CancellationToken ct)
    {
        var currentUrl = item.EffectiveUrl;
        for (int depth = 0; depth < 3; depth++)
        {
            var bytes = await DownloadBytesWithRetryAsync(client, currentUrl, item, settings, ct).ConfigureAwait(false);
            var text = System.Text.Encoding.UTF8.GetString(bytes);

            if (!text.Contains("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
                return (currentUrl, text);

            // Pick highest bandwidth stream automatically
            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var baseUri = new Uri(currentUrl);
            string? bestUrl = null;
            long bestBw = -1;

            for (int i = 0; i < lines.Length - 1; i++)
            {
                if (!lines[i].StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (lines[i + 1].StartsWith('#'))
                    continue;

                long bw = 0;
                var m = BandwidthRegex().Match(lines[i]);
                if (m.Success) long.TryParse(m.Groups[1].Value, out bw);

                if (bw >= bestBw)
                {
                    bestBw = bw;
                    bestUrl = new Uri(baseUri, lines[i + 1]).ToString();
                }
            }

            if (bestUrl is null)
                return (currentUrl, text);
            currentUrl = bestUrl;
        }

        throw new InvalidOperationException("HLS ana oynatma listesi çözümlenemedi.");
    }

    private static (string? InitUrl, List<HlsSegmentEntry> Entries) ParseMediaPlaylist(string playlistUrl, string playlistText)
    {
        var lines = playlistText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var baseUri = new Uri(playlistUrl);
        var entries = new List<HlsSegmentEntry>();

        int mediaSeq = 0;
        string? currentKeyUrl = null;
        byte[]? currentExplicitIv = null;
        string? initUrl = null;
        bool expectSegment = false;

        foreach (var line in lines)
        {
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(line["#EXT-X-MEDIA-SEQUENCE:".Length..], out mediaSeq);
            }
            else if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
            {
                var m = UriAttrRegex().Match(line);
                if (m.Success)
                    initUrl = new Uri(baseUri, m.Groups[1].Value).ToString();
            }
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase))
            {
                var method = MethodAttrRegex().Match(line);
                if (method.Success && method.Groups[1].Value.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                {
                    currentKeyUrl = null;
                    currentExplicitIv = null;
                }
                else if (method.Success && method.Groups[1].Value.Equals("AES-128", StringComparison.OrdinalIgnoreCase))
                {
                    var uriMatch = UriAttrRegex().Match(line);
                    currentKeyUrl = uriMatch.Success ? new Uri(baseUri, uriMatch.Groups[1].Value).ToString() : null;

                    var ivMatch = IvAttrRegex().Match(line);
                    currentExplicitIv = ivMatch.Success ? ParseHexIv(ivMatch.Groups[1].Value) : null;
                }
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                expectSegment = true;
            }
            else if (!line.StartsWith('#') && expectSegment)
            {
                var segUrl = new Uri(baseUri, line).ToString();
                entries.Add(new HlsSegmentEntry(mediaSeq + entries.Count, segUrl, currentKeyUrl, currentExplicitIv));
                expectSegment = false;
            }
        }

        return (initUrl, entries);
    }

    private static async Task<byte[]> DownloadBytesWithRetryAsync(
        HttpClient client,
        string url,
        DownloadItem item,
        AppSettings settings,
        CancellationToken ct)
    {
        int maxRetries = Math.Clamp(settings.MaxRetries, 1, 10);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await DownloadBytesAsync(client, url, item, settings, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < maxRetries)
            {
                DiagnosticLogger.LogItem(item, "HLS", $"Parça deneme {attempt}/{maxRetries} hatası ({url}): {ex.GetType().Name}: {ex.Message}");
                await Task.Delay(attempt * 500, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<byte[]> DownloadBytesAsync(
        HttpClient client,
        string url,
        DownloadItem item,
        AppSettings settings,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        HttpClientFactory.ApplyItemHeaders(req, item, settings);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private static byte[] DecryptAes128Cbc(byte[] cipher, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(cipher, 0, cipher.Length);
    }

    private static byte[] CreateSequenceIv(int sequenceNumber)
    {
        var iv = new byte[16];
        iv[12] = (byte)((sequenceNumber >> 24) & 0xFF);
        iv[13] = (byte)((sequenceNumber >> 16) & 0xFF);
        iv[14] = (byte)((sequenceNumber >> 8) & 0xFF);
        iv[15] = (byte)(sequenceNumber & 0xFF);
        return iv;
    }

    private static byte[] ParseHexIv(string hex)
    {
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            hex = hex[2..];
        hex = hex.PadLeft(32, '0');
        return Convert.FromHexString(hex);
    }

    private static string GetSegFilePath(string workDir, int index) =>
        Path.Combine(workDir, $"seg_{index:D6}.bin");

    [GeneratedRegex(@"BANDWIDTH=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex BandwidthRegex();

    [GeneratedRegex(@"URI=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex UriAttrRegex();

    [GeneratedRegex(@"METHOD=([A-Z0-9-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MethodAttrRegex();

    [GeneratedRegex(@"IV=(0x[0-9a-fA-F]+)", RegexOptions.IgnoreCase)]
    private static partial Regex IvAttrRegex();
}
