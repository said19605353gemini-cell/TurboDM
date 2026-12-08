using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public sealed class SegmentedDownloadEngine
{
    private const long MinDynamicSplitSize = MinInitialSegmentSize * 2; // 128 KB
    private const long MinInitialSegmentSize = 64 * 1024; // 64 KB
    private const int ReadBufferSize = 32 * 1024;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private readonly UrlProbeService _probeService = new();

    public sealed record ProgressSnapshot(DownloadItem Item);

    public async Task DownloadAsync(
        DownloadItem item,
        AppSettings settings,
        SpeedThrottler globalThrottler,
        SpeedThrottler itemThrottler,
        Action<DownloadItem>? onProgress,
        CancellationToken ct)
    {
        item.ErrorMessage = null;
        itemThrottler.BytesPerSecond = item.SpeedLimitBytesPerSec;

        Directory.CreateDirectory(settings.TempDirectory);
        Directory.CreateDirectory(item.SaveDirectory);

        if (string.IsNullOrWhiteSpace(item.TempPartPath))
            item.TempPartPath = Path.Combine(settings.TempDirectory, $"{item.Id}.tdm.part");

        var metaPath = item.TempPartPath + ".meta";
        var isResumingExisting = TryLoadMetaIfValid(item, metaPath);

        if (!isResumingExisting || item.TotalBytes < 0)
        {
            item.Status = DownloadStatus.Probing;
            onProgress?.Invoke(item);

            var probe = await _probeService.ProbeAsync(item.EffectiveUrl, settings, item, ct).ConfigureAwait(false);
            if (!probe.Success)
            {
                item.Status = DownloadStatus.Error;
                item.ErrorMessage = probe.ErrorMessage ?? "Sunucuya bağlanılamadı.";
                onProgress?.Invoke(item);
                return;
            }

            // Verify if server file changed when resuming
            bool serverChanged = isResumingExisting &&
                                 ((item.TotalBytes > 0 && probe.TotalBytes > 0 && item.TotalBytes != probe.TotalBytes) ||
                                  (!string.IsNullOrEmpty(item.ETag) && !string.IsNullOrEmpty(probe.ETag) && item.ETag != probe.ETag));

            item.FinalUrl = probe.FinalUrl;
            item.TotalBytes = probe.TotalBytes;
            item.IsResumable = probe.IsResumable;
            item.ContentType = probe.ContentType;
            item.ETag = probe.ETag;
            item.LastModified = probe.LastModified;

            if (string.IsNullOrWhiteSpace(item.FileName) || item.FileName == "download.bin")
            {
                item.FileName = probe.FileName;
                item.Category = CategoryClassifier.Classify(item.FileName, item.ContentType);
            }

            if (serverChanged)
            {
                isResumingExisting = false;
                item.Segments.Clear();
                item.DownloadedBytes = 0;
                TryDeleteFile(item.TempPartPath);
                TryDeleteFile(metaPath);
            }
        }

        // Zero-byte fast path
        if (item.TotalBytes == 0)
        {
            var emptyDest = CategoryClassifier.ResolveUniquePath(item.SaveDirectory, item.FileName, settings.DuplicateRule);
            item.FileName = Path.GetFileName(emptyDest);
            await File.WriteAllBytesAsync(emptyDest, [], ct).ConfigureAwait(false);
            item.DownloadedBytes = 0;
            item.Status = DownloadStatus.Completed;
            item.CompletedAt = DateTime.Now;
            item.SpeedBytesPerSec = 0;
            TryDeleteFile(metaPath);
            TryDeleteFile(item.TempPartPath);
            onProgress?.Invoke(item);
            return;
        }

        // Setup segments
        if (!isResumingExisting || item.Segments.Count == 0 || !item.IsResumable)
        {
            InitializeSegments(item);
        }
        else
        {
            foreach (var seg in item.Segments)
            {
                if (seg.RemainingBytes <= 0 && seg.EndByte >= seg.StartByte)
                    seg.Status = SegmentStatus.Completed;
                else
                    seg.Status = SegmentStatus.Pending;
            }
            RebalancePendingSegmentsForConnections(item);
        }

        item.Status = DownloadStatus.Downloading;
        onProgress?.Invoke(item);

        var segmentLock = new Lock();
        var inFlightEnd = new Dictionary<int, long>();
        using var client = HttpClientFactory.Create(settings);

        using var fileHandle = File.OpenHandle(
            item.TempPartPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.ReadWrite,
            FileOptions.Asynchronous);

        if (item.TotalBytes > 0 && RandomAccess.GetLength(fileHandle) < item.TotalBytes)
        {
            try { RandomAccess.SetLength(fileHandle, item.TotalBytes); }
            catch { /* Some filesystems disallow preallocation; positional writes still expand file */ }
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        int GetDesiredWorkerCount() =>
            item.IsResumable && item.TotalBytes > 0
                ? Math.Clamp(item.MaxConnections, 1, 32)
                : 1;

        var workerLock = new Lock();
        var workers = new Dictionary<int, (CancellationTokenSource Cts, Task Task, bool CancelRequested)>();
        var allDoneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int nextWorkerId = 0;
        bool shuttingDown = false;
        Exception? fatalError = null;

        bool HasPendingWorkLocked()
        {
            lock (segmentLock)
            {
                return item.Segments.Any(s =>
                    s.Status == SegmentStatus.Pending &&
                    (s.EndByte < 0 || s.RemainingBytes > 0));
            }
        }

        void SpawnWorkerLocked()
        {
            int workerId = ++nextWorkerId;
            var workerCts = CancellationTokenSource.CreateLinkedTokenSource(linkedCts.Token);

            var task = Task.Run(async () =>
            {
                try
                {
                    await RunWorkerAsync(
                        item, settings, client, fileHandle,
                        globalThrottler, itemThrottler,
                        segmentLock, inFlightEnd,
                        linkedCts.Token, workerCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (linkedCts.IsCancellationRequested || workerCts.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    lock (workerLock)
                    {
                        fatalError ??= ex;
                        shuttingDown = true;
                    }
                    await linkedCts.CancelAsync().ConfigureAwait(false);
                }
                finally
                {
                    bool shouldCheckCompletion = false;
                    bool shouldRespawnPending = false;
                    bool wasScaleDown = !linkedCts.IsCancellationRequested && workerCts.IsCancellationRequested;

                    lock (workerLock)
                    {
                        workers.Remove(workerId);
                        int remainingActive = workers.Values.Count(w => !w.CancelRequested);

                        if (shuttingDown || linkedCts.IsCancellationRequested || fatalError is not null)
                        {
                            shouldCheckCompletion = workers.Count == 0;
                        }
                        else if (workers.Count == 0 || (wasScaleDown && remainingActive < GetDesiredWorkerCount()))
                        {
                            shouldRespawnPending = HasPendingWorkLocked();
                            shouldCheckCompletion = workers.Count == 0 && !shouldRespawnPending;
                        }
                    }

                    workerCts.Dispose();

                    if (shouldRespawnPending)
                        ReconcileWorkers(allowSplitWithoutPending: false);
                    else if (shouldCheckCompletion)
                        allDoneTcs.TrySetResult();
                }
            }, CancellationToken.None);

            workers[workerId] = (workerCts, task, false);
        }

        void ReconcileWorkers(bool allowSplitWithoutPending)
        {
            List<CancellationTokenSource>? toCancel = null;

            lock (workerLock)
            {
                if (shuttingDown || linkedCts.IsCancellationRequested)
                    return;

                int desired = GetDesiredWorkerCount();
                int activeCount = workers.Values.Count(w => !w.CancelRequested);

                if (activeCount < desired)
                {
                    bool canSpawn = allowSplitWithoutPending || HasPendingWorkLocked();
                    if (canSpawn)
                    {
                        int toSpawn = desired - activeCount;
                        for (int i = 0; i < toSpawn; i++)
                            SpawnWorkerLocked();
                    }
                }
                else if (activeCount > desired)
                {
                    int excess = activeCount - desired;
                    foreach (var key in workers.Keys.OrderByDescending(k => k))
                    {
                        if (excess == 0)
                            break;
                        var entry = workers[key];
                        if (entry.CancelRequested)
                            continue;
                        workers[key] = (entry.Cts, entry.Task, true);
                        toCancel ??= [];
                        toCancel.Add(entry.Cts);
                        excess--;
                    }
                }
            }

            if (toCancel is not null)
            {
                foreach (var wCts in toCancel)
                {
                    try { wCts.Cancel(); } catch { }
                }
            }
        }

        void OnMaxConnectionsChanged(int newMax)
        {
            DiagnosticLogger.LogItem(item, "Segmented", $"Bağlantı sayısı canlı güncellendi: {newMax}");
            ReconcileWorkers(allowSplitWithoutPending: true);
        }

        item.MaxConnectionsChanged += OnMaxConnectionsChanged;

        var monitorTask = RunMonitorLoopAsync(
            item, metaPath, segmentLock, onProgress,
            () => ReconcileWorkers(allowSplitWithoutPending: false),
            linkedCts.Token);

        int initialWorkers = GetDesiredWorkerCount();
        DiagnosticLogger.LogItem(item, "Segmented",
            $"Motor çalışıyor | Resuming={isResumingExisting} | Resumable={item.IsResumable} | TotalBytes={item.TotalBytes} | Workers={initialWorkers} | Segments={item.Segments.Count}");

        try
        {
            using var cancelReg = linkedCts.Token.Register(() => allDoneTcs.TrySetResult());
            ReconcileWorkers(allowSplitWithoutPending: true);
            await allDoneTcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal pause/cancel
        }
        catch (Exception ex)
        {
            fatalError ??= ex;
        }
        finally
        {
            item.MaxConnectionsChanged -= OnMaxConnectionsChanged;
            lock (workerLock) { shuttingDown = true; }
            await linkedCts.CancelAsync().ConfigureAwait(false);

            Task[] remainingTasks;
            lock (workerLock)
            {
                remainingTasks = [.. workers.Values.Select(w => w.Task)];
            }
            if (remainingTasks.Length > 0)
            {
                try { await Task.WhenAll(remainingTasks).ConfigureAwait(false); } catch { }
            }

            try { await monitorTask.ConfigureAwait(false); } catch { }
        }

        // Recalculate accurate total bytes
        lock (segmentLock)
        {
            item.DownloadedBytes = item.Segments.Sum(s => s.DownloadedBytes);
            foreach (var s in item.Segments)
                s.SpeedBytesPerSec = 0;
        }
        item.SpeedBytesPerSec = 0;

        if (ct.IsCancellationRequested)
        {
            foreach (var s in item.Segments.Where(s => s.Status is SegmentStatus.Downloading or SegmentStatus.Connecting))
                s.Status = SegmentStatus.Paused;

            item.Status = DownloadStatus.Paused;
            SaveMeta(item, metaPath);
            onProgress?.Invoke(item);
            return;
        }

        if (fatalError is not null || item.Segments.Any(s => s.Status == SegmentStatus.Error) ||
            (item.TotalBytes > 0 && item.DownloadedBytes < item.TotalBytes))
        {
            item.Status = DownloadStatus.Error;
            item.ErrorMessage ??= fatalError?.Message ??
                                  item.Segments.FirstOrDefault(s => !string.IsNullOrEmpty(s.LastError))?.LastError ??
                                  "İndirme tamamlanamadı.";
            if (fatalError is not null)
                DiagnosticLogger.LogException("Segmented", fatalError, item, "Kritik segment motoru hatası");
            else
                DiagnosticLogger.LogItem(item, "Segmented", $"İndirme hata ile durdu: {item.ErrorMessage} ({item.DownloadedBytes}/{item.TotalBytes} bytes)");
            SaveMeta(item, metaPath);
            onProgress?.Invoke(item);
            return;
        }

        // Finalize file move outside FileHandle scope
        fileHandle.Dispose();

        item.Status = DownloadStatus.Merging;
        onProgress?.Invoke(item);

        var finalDest = CategoryClassifier.ResolveUniquePath(item.SaveDirectory, item.FileName, settings.DuplicateRule);
        item.FileName = Path.GetFileName(finalDest);

        if (File.Exists(finalDest))
            File.Delete(finalDest);
        File.Move(item.TempPartPath, finalDest);
        TryDeleteFile(metaPath);

        if (item.TotalBytes < 0)
            item.TotalBytes = new FileInfo(finalDest).Length;

        if (item.TotalBytes <= 256L * 1024 * 1024)
        {
            var (md5, sha256) = await ComputeChecksumsAsync(finalDest, CancellationToken.None).ConfigureAwait(false);
            item.Md5 = md5;
            item.Sha256 = sha256;
        }

        item.Status = DownloadStatus.Completed;
        item.CompletedAt = DateTime.Now;
        item.SpeedBytesPerSec = 0;
        onProgress?.Invoke(item);
    }

    private static void RebalancePendingSegmentsForConnections(DownloadItem item)
    {
        if (!item.IsResumable || item.TotalBytes <= 0)
            return;

        int targetCount = Math.Clamp(item.MaxConnections, 1, 32);
        var pending = item.Segments
            .Where(s => s.Status == SegmentStatus.Pending && s.EndByte >= s.StartByte && s.RemainingBytes > 0)
            .ToList();

        while (pending.Count < targetCount)
        {
            var largest = pending
                .Where(s => s.RemainingBytes >= MinInitialSegmentSize * 2)
                .OrderByDescending(s => s.RemainingBytes)
                .FirstOrDefault();

            if (largest is null)
                break;

            long currentOffset = largest.StartByte + largest.DownloadedBytes;
            long remaining = largest.EndByte - currentOffset + 1;
            long splitPoint = currentOffset + (remaining / 2);
            long oldEnd = largest.EndByte;

            largest.EndByte = splitPoint - 1;
            var extraSeg = new SegmentInfo
            {
                Index = item.Segments.Count,
                StartByte = splitPoint,
                EndByte = oldEnd,
                DownloadedBytes = 0,
                Status = SegmentStatus.Pending
            };
            item.Segments.Add(extraSeg);
            pending.Add(extraSeg);
        }
    }

    private static void InitializeSegments(DownloadItem item)
    {
        item.Segments.Clear();
        item.DownloadedBytes = 0;

        if (!item.IsResumable || item.TotalBytes <= 0)
        {
            item.Segments.Add(new SegmentInfo
            {
                Index = 0,
                StartByte = 0,
                EndByte = item.TotalBytes > 0 ? item.TotalBytes - 1 : -1,
                Status = SegmentStatus.Pending
            });
            return;
        }

        int count = Math.Clamp(item.MaxConnections, 1, 32);
        while (count > 1 && item.TotalBytes / count < MinInitialSegmentSize)
            count--;

        long chunkSize = item.TotalBytes / count;
        long cursor = 0;

        for (int i = 0; i < count; i++)
        {
            long start = cursor;
            long end = (i == count - 1) ? item.TotalBytes - 1 : (cursor + chunkSize - 1);
            item.Segments.Add(new SegmentInfo
            {
                Index = i,
                StartByte = start,
                EndByte = end,
                Status = SegmentStatus.Pending
            });
            cursor = end + 1;
        }
    }

    private static async Task RunWorkerAsync(
        DownloadItem item,
        AppSettings settings,
        HttpClient client,
        SafeFileHandle fileHandle,
        SpeedThrottler globalThrottler,
        SpeedThrottler itemThrottler,
        Lock segmentLock,
        Dictionary<int, long> inFlightEnd,
        CancellationToken mainCt,
        CancellationToken workerCt)
    {
        while (!mainCt.IsCancellationRequested && !workerCt.IsCancellationRequested)
        {
            SegmentInfo? seg = AcquireNextOrSplitSegment(item, segmentLock, inFlightEnd);
            if (seg is null)
                return;

            await DownloadSegmentWithRetryAsync(
                item, seg, settings, client, fileHandle,
                globalThrottler, itemThrottler, segmentLock, inFlightEnd,
                mainCt, workerCt).ConfigureAwait(false);
        }
    }

    private static SegmentInfo? AcquireNextOrSplitSegment(
        DownloadItem item,
        Lock segmentLock,
        Dictionary<int, long> inFlightEnd)
    {
        lock (segmentLock)
        {
            var pending = item.Segments.FirstOrDefault(s =>
                s.Status == SegmentStatus.Pending &&
                (s.EndByte < 0 || s.RemainingBytes > 0));

            if (pending is not null)
            {
                pending.Status = SegmentStatus.Connecting;
                return pending;
            }

            if (!item.IsResumable || item.TotalBytes <= 0)
                return null;

            // Dynamic segment splitting: find active segment with largest remaining safe bytes
            SegmentInfo? candidate = null;
            long maxSafeRemaining = 0;
            long candidateSafeStart = 0;

            foreach (var active in item.Segments)
            {
                if (active.Status != SegmentStatus.Downloading || active.EndByte < active.StartByte)
                    continue;

                long committedEnd = active.StartByte + active.DownloadedBytes;
                long reservedEnd = inFlightEnd.TryGetValue(active.Index, out var inf) ? inf + 1 : committedEnd;
                long safeStart = Math.Max(committedEnd, reservedEnd);
                long remaining = active.EndByte - safeStart + 1;

                if (remaining >= MinDynamicSplitSize && remaining > maxSafeRemaining)
                {
                    maxSafeRemaining = remaining;
                    candidate = active;
                    candidateSafeStart = safeStart;
                }
            }

            if (candidate is null)
                return null;

            long splitPoint = candidateSafeStart + (maxSafeRemaining / 2);
            long originalEnd = candidate.EndByte;
            candidate.EndByte = splitPoint - 1;

            var newSeg = new SegmentInfo
            {
                Index = item.Segments.Count,
                StartByte = splitPoint,
                EndByte = originalEnd,
                Status = SegmentStatus.Connecting
            };
            item.Segments.Add(newSeg);
            return newSeg;
        }
    }

    private static async Task DownloadSegmentWithRetryAsync(
        DownloadItem item,
        SegmentInfo seg,
        AppSettings settings,
        HttpClient client,
        SafeFileHandle fileHandle,
        SpeedThrottler globalThrottler,
        SpeedThrottler itemThrottler,
        Lock segmentLock,
        Dictionary<int, long> inFlightEnd,
        CancellationToken mainCt,
        CancellationToken workerCt)
    {
        int maxRetries = Math.Clamp(settings.MaxRetries, 0, 20);
        int attempt = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);

        void ReturnSegmentAsPendingIfIncomplete()
        {
            lock (segmentLock)
            {
                if (seg.Status != SegmentStatus.Completed && seg.Status != SegmentStatus.Error)
                {
                    seg.Status = SegmentStatus.Pending;
                    seg.SpeedBytesPerSec = 0;
                }
            }
        }

        try
        {
            while (!mainCt.IsCancellationRequested && !workerCt.IsCancellationRequested)
            {
                long startOffset;
                long endOffset;
                lock (segmentLock)
                {
                    startOffset = seg.StartByte + seg.DownloadedBytes;
                    endOffset = seg.EndByte;
                    if (endOffset >= seg.StartByte && startOffset > endOffset)
                    {
                        seg.Status = SegmentStatus.Completed;
                        seg.SpeedBytesPerSec = 0;
                        return;
                    }
                    seg.Status = SegmentStatus.Connecting;
                    seg.LastError = null;
                }

                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, item.EffectiveUrl);
                    HttpClientFactory.ApplyItemHeaders(req, item, settings);

                    if (item.IsResumable && endOffset >= startOffset)
                        req.Headers.Range = new RangeHeaderValue(startOffset, endOffset);
                    else if (item.IsResumable && startOffset > 0)
                        req.Headers.Range = new RangeHeaderValue(startOffset, null);

                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, workerCt).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode && resp.StatusCode != HttpStatusCode.PartialContent)
                        throw new HttpRequestException($"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");

                    if (item.IsResumable && startOffset > 0 && resp.StatusCode == HttpStatusCode.OK)
                    {
                        // Server ignored Range header; only segment 0 can fall back if resetting
                        if (seg.Index == 0 && item.Segments.Count == 1)
                        {
                            seg.DownloadedBytes = 0;
                            item.IsResumable = false;
                        }
                        else
                        {
                            throw new InvalidOperationException("Sunucu aralık (Range) isteğini reddetti.");
                        }
                    }

                    lock (segmentLock)
                    {
                        seg.Status = SegmentStatus.Downloading;
                    }

                    await using var stream = await resp.Content.ReadAsStreamAsync(workerCt).ConfigureAwait(false);

                    while (!mainCt.IsCancellationRequested && !workerCt.IsCancellationRequested)
                    {
                        int read = await stream.ReadAsync(buffer.AsMemory(0, ReadBufferSize), workerCt).ConfigureAwait(false);
                        if (read == 0)
                            break;

                        long writeOffset;
                        int writeLen;

                        lock (segmentLock)
                        {
                            writeOffset = seg.StartByte + seg.DownloadedBytes;
                            if (seg.EndByte >= seg.StartByte)
                            {
                                long allowed = seg.EndByte - writeOffset + 1;
                                if (allowed <= 0)
                                {
                                    seg.Status = SegmentStatus.Completed;
                                    seg.SpeedBytesPerSec = 0;
                                    return;
                                }
                                writeLen = (int)Math.Min(read, allowed);
                            }
                            else
                            {
                                writeLen = read;
                            }

                            inFlightEnd[seg.Index] = writeOffset + writeLen - 1;
                        }

                        if (itemThrottler.BytesPerSecond > 0)
                            await itemThrottler.ThrottleAsync(writeLen, workerCt).ConfigureAwait(false);
                        if (globalThrottler.BytesPerSecond > 0)
                            await globalThrottler.ThrottleAsync(writeLen, workerCt).ConfigureAwait(false);

                        await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, writeLen), writeOffset, mainCt).ConfigureAwait(false);

                        lock (segmentLock)
                        {
                            seg.AddDownloaded(writeLen);
                            if (seg.EndByte >= seg.StartByte && seg.StartByte + seg.DownloadedBytes > seg.EndByte)
                            {
                                seg.Status = SegmentStatus.Completed;
                                seg.SpeedBytesPerSec = 0;
                                return;
                            }
                        }
                    }

                    if (!mainCt.IsCancellationRequested && workerCt.IsCancellationRequested)
                    {
                        ReturnSegmentAsPendingIfIncomplete();
                        return;
                    }

                    // Stream ended naturally
                    lock (segmentLock)
                    {
                        if (seg.EndByte < 0 || seg.RemainingBytes == 0)
                        {
                            seg.Status = SegmentStatus.Completed;
                            seg.SpeedBytesPerSec = 0;
                            return;
                        }
                    }

                    throw new IOException("Bağlantı veri tamamlanmadan kapandı.");
                }
                catch (OperationCanceledException) when (mainCt.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (workerCt.IsCancellationRequested)
                {
                    ReturnSegmentAsPendingIfIncomplete();
                    return;
                }
                catch (Exception ex)
                {
                    attempt++;
                    seg.LastError = ex.Message;
                    seg.SpeedBytesPerSec = 0;
                    DiagnosticLogger.LogItem(item, "Segmented",
                        $"Segment #{seg.Index} deneme {attempt}/{maxRetries} hatası ({startOffset}..{endOffset}): {ex.GetType().Name}: {ex.Message}");

                    if (!item.IsResumable && seg.DownloadedBytes > 0)
                    {
                        // Non-resumable download cannot safely continue mid-stream unless restarted
                        seg.DownloadedBytes = 0;
                    }

                    if (attempt > maxRetries)
                    {
                        lock (segmentLock) { seg.Status = SegmentStatus.Error; }
                        DiagnosticLogger.LogException("Segmented", ex, item, $"Segment #{seg.Index} tüm denemelerde başarısız oldu");
                        throw;
                    }

                    int delayMs = Math.Min(8000, 500 * (1 << Math.Min(attempt - 1, 4)));
                    try
                    {
                        await Task.Delay(delayMs, workerCt).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!mainCt.IsCancellationRequested && workerCt.IsCancellationRequested)
                    {
                        ReturnSegmentAsPendingIfIncomplete();
                        return;
                    }
                }
            }

            if (!mainCt.IsCancellationRequested && workerCt.IsCancellationRequested)
                ReturnSegmentAsPendingIfIncomplete();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            lock (segmentLock) { inFlightEnd.Remove(seg.Index); }
        }
    }

    private static async Task RunMonitorLoopAsync(
        DownloadItem item,
        string metaPath,
        Lock segmentLock,
        Action<DownloadItem>? onProgress,
        Action? onTick,
        CancellationToken ct)
    {
        var lastSegBytes = new Dictionary<int, long>();
        long lastTotalBytes = item.DownloadedBytes;
        long lastTick = Environment.TickCount64;
        long lastSaveTick = lastTick;

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                long now = Environment.TickCount64;
                double dt = Math.Max(0.05, (now - lastTick) / 1000.0);
                lastTick = now;

                long total = 0;
                lock (segmentLock)
                {
                    foreach (var seg in item.Segments)
                    {
                        long cur = seg.DownloadedBytes;
                        total += cur;
                        long prev = lastSegBytes.GetValueOrDefault(seg.Index, cur);
                        double inst = Math.Max(0, (cur - prev) / dt);
                        seg.SpeedBytesPerSec = seg.Status == SegmentStatus.Downloading
                            ? (seg.SpeedBytesPerSec * 0.6) + (inst * 0.4)
                            : 0;
                        lastSegBytes[seg.Index] = cur;
                    }
                }

                double totalInst = Math.Max(0, (total - lastTotalBytes) / dt);
                item.DownloadedBytes = total;
                item.SpeedBytesPerSec = (item.SpeedBytesPerSec * 0.55) + (totalInst * 0.45);
                lastTotalBytes = total;

                if (now - lastSaveTick >= 2000)
                {
                    SaveMeta(item, metaPath);
                    lastSaveTick = now;
                }

                onTick?.Invoke();
                onProgress?.Invoke(item);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public static async Task<(string Md5, string Sha256)> ComputeChecksumsAsync(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        using var md5 = MD5.Create();
        using var sha256 = SHA256.Create();

        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                md5.TransformBlock(buffer, 0, read, null, 0);
                sha256.TransformBlock(buffer, 0, read, null, 0);
            }
            md5.TransformFinalBlock([], 0, 0);
            sha256.TransformFinalBlock([], 0, 0);

            return (
                Convert.ToHexStringLower(md5.Hash!),
                Convert.ToHexStringLower(sha256.Hash!)
            );
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private sealed class SegmentMetaFile
    {
        public string Url { get; set; } = string.Empty;
        public long TotalBytes { get; set; }
        public string? ETag { get; set; }
        public List<SegmentInfo> Segments { get; set; } = [];
    }

    private static void SaveMeta(DownloadItem item, string metaPath)
    {
        try
        {
            var meta = new SegmentMetaFile
            {
                Url = item.EffectiveUrl,
                TotalBytes = item.TotalBytes,
                ETag = item.ETag,
                Segments = item.Segments
            };
            var tmp = metaPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(meta, JsonOpts));
            File.Move(tmp, metaPath, overwrite: true);
        }
        catch
        {
            // Ignore transient save errors
        }
    }

    private static bool TryLoadMetaIfValid(DownloadItem item, string metaPath)
    {
        try
        {
            if (!File.Exists(item.TempPartPath) || !File.Exists(metaPath))
                return false;

            var meta = JsonSerializer.Deserialize<SegmentMetaFile>(File.ReadAllText(metaPath));
            if (meta is null || meta.Segments.Count == 0 || meta.TotalBytes <= 0)
                return false;

            item.TotalBytes = meta.TotalBytes;
            item.ETag ??= meta.ETag;
            item.Segments = meta.Segments;
            item.DownloadedBytes = item.Segments.Sum(s => s.DownloadedBytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
