using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using TurboDM.Core.Models;

namespace TurboDM.Core.Services;

public sealed class ExternalDownloadRequest
{
    public string Url { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public string? Referer { get; set; }
    public string? UserAgent { get; set; }
    public string? Cookie { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public bool AutoStart { get; set; }
    public string? SourceTitle { get; set; }
    public bool IsVideoPage { get; set; }
    public bool AudioOnly { get; set; }
    public string? PreferredQuality { get; set; }
}

public sealed class ExternalGrabRequest
{
    public string PageUrl { get; set; } = string.Empty;
    public List<string> Links { get; set; } = [];
}

public sealed class DownloadManager : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _dataDir;
    private readonly string _downloadsPath;
    private readonly string _queuesPath;
    private readonly string _settingsPath;

    private readonly Lock _stateLock = new();
    private readonly SegmentedDownloadEngine _segmentedEngine = new();
    private readonly HlsDownloadEngine _hlsEngine = new();
    private readonly VideoSiteDownloadEngine _videoEngine = new();

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeCts = new();
    private readonly ConcurrentDictionary<string, SpeedThrottler> _itemThrottlers = new();
    private readonly SpeedThrottler _globalThrottler = new(0);

    private readonly CancellationTokenSource _schedulerCts = new();
    private readonly Task _schedulerTask;
    private readonly Dictionary<string, DateTime> _lastScheduleTrigger = new();

    public AppSettings Settings { get; private set; } = new();
    public List<DownloadItem> Items { get; private set; } = [];
    public List<DownloadQueue> Queues { get; private set; } = [];

    public event Action<DownloadItem>? DownloadAdded;
    public event Action<DownloadItem>? DownloadUpdated;
    public event Action<DownloadItem>? DownloadRemoved;
    public event Action<DownloadItem>? DownloadCompleted;
    public event Action<PostCompletionAction, string>? CompletionActionRequested;
    public event Action<ExternalDownloadRequest>? ExternalDownloadRequested;
    public event Action<ExternalGrabRequest>? ExternalGrabRequested;

    public DownloadManager(string? dataDirectory = null)
    {
        _dataDir = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TurboDM")
            : dataDirectory;

        Directory.CreateDirectory(_dataDir);
        _downloadsPath = Path.Combine(_dataDir, "downloads.json");
        _queuesPath = Path.Combine(_dataDir, "queues.json");
        _settingsPath = Path.Combine(_dataDir, "settings.json");

        LoadState();
        _schedulerTask = Task.Run(() => RunSchedulerLoopAsync(_schedulerCts.Token));
    }

    public SpeedThrottler GlobalThrottler => _globalThrottler;

    public void UpdateSettings(AppSettings updated)
    {
        lock (_stateLock)
        {
            Settings = updated;
            LocalizationService.CurrentLanguage = updated.Language;
            _globalThrottler.BytesPerSecond = updated.GlobalSpeedLimitKBps > 0
                ? updated.GlobalSpeedLimitKBps * 1024
                : 0;
            SaveSettingsUnlocked();
        }
    }

    public void SetItemSpeedLimit(string itemId, long bytesPerSec)
    {
        var item = GetItem(itemId);
        if (item is null) return;
        item.SpeedLimitBytesPerSec = Math.Max(0, bytesPerSec);
        if (_itemThrottlers.TryGetValue(itemId, out var throttler))
            throttler.BytesPerSecond = item.SpeedLimitBytesPerSec;
        SaveDownloads();
    }

    public bool UpdateItemMaxConnections(string itemId, int maxConnections)
    {
        var item = GetItem(itemId);
        if (item is null) return false;
        if (item.Status == DownloadStatus.Completed)
            return false;
        if (item.Status is DownloadStatus.Downloading or DownloadStatus.Merging &&
            !item.IsResumable && !item.IsHlsStream && !item.IsVideoPage && item.Segments.Count > 0)
            return false;

        int clamped = Math.Clamp(maxConnections, 1, 32);
        if (item.MaxConnections == clamped)
            return true;

        item.MaxConnections = clamped;
        DiagnosticLogger.LogItem(item, "Manager", $"Bağlantı sayısı güncellendi -> {item.MaxConnections} (Durum={item.Status})");
        item.NotifyMaxConnectionsChanged();
        SaveDownloads();
        DownloadUpdated?.Invoke(item);
        return true;
    }

    public DownloadItem? GetItem(string id)
    {
        lock (_stateLock)
            return Items.FirstOrDefault(i => i.Id == id);
    }

    public List<DownloadItem> GetItemsSnapshot()
    {
        lock (_stateLock)
            return Items.ToList();
    }

    public List<DownloadQueue> GetQueuesSnapshot()
    {
        lock (_stateLock)
            return Queues.ToList();
    }

    public (int ActiveCount, double TotalSpeedBytesPerSec) GetLiveStats()
    {
        lock (_stateLock)
        {
            int active = 0;
            double speed = 0;
            foreach (var item in Items)
            {
                if (item.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging)
                {
                    active++;
                    speed += item.SpeedBytesPerSec;
                }
            }
            return (active, speed);
        }
    }

    public DownloadItem AddDownload(
        string url,
        string? fileName = null,
        string? saveDirectory = null,
        int? maxConnections = null,
        string? queueId = null,
        bool startImmediately = true,
        bool isHls = false,
        string? referer = null,
        string? userAgent = null,
        string? cookie = null,
        Dictionary<string, string>? customHeaders = null,
        string? description = null,
        long? knownTotalBytes = null,
        bool? knownResumable = null,
        bool isVideoPage = false,
        string? selectedFormatSelector = null,
        bool audioOnly = false)
    {
        var cleanName = string.IsNullOrWhiteSpace(fileName)
            ? GuessFileNameFromUrl(url)
            : CategoryClassifier.SanitizeFileName(fileName);

        var category = (isVideoPage && !audioOnly)
            ? DownloadCategory.Video
            : (audioOnly ? DownloadCategory.Music : CategoryClassifier.Classify(cleanName));
        var targetDir = !string.IsNullOrWhiteSpace(saveDirectory)
            ? saveDirectory
            : Settings.GetTargetDirectory(category);

        var item = new DownloadItem
        {
            Url = url.Trim(),
            FileName = cleanName,
            SaveDirectory = targetDir,
            Category = category,
            MaxConnections = Math.Clamp(maxConnections ?? Settings.MaxConnectionsPerDownload, 1, 32),
            QueueId = string.IsNullOrWhiteSpace(queueId) ? "main" : queueId,
            Status = DownloadStatus.Queued,
            IsHlsStream = isHls || url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase),
            IsVideoPage = isVideoPage || VideoSiteService.IsKnownVideoSiteUrl(url),
            SelectedFormatSelector = selectedFormatSelector,
            AudioOnly = audioOnly,
            Referer = referer,
            UserAgent = userAgent,
            CookieHeader = cookie,
            CustomHeaders = customHeaders is not null
                ? new Dictionary<string, string>(customHeaders, StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase),
            Description = description,
            TotalBytes = knownTotalBytes ?? -1,
            IsResumable = knownResumable ?? false,
            TempPartPath = Path.Combine(Settings.TempDirectory, $"{Guid.NewGuid():N}.tdm.part")
        };

        lock (_stateLock)
        {
            Items.Insert(0, item);
            var q = Queues.FirstOrDefault(x => x.Id == item.QueueId) ?? Queues.First();
            item.QueueId = q.Id;
            if (!q.ItemIds.Contains(item.Id))
                q.ItemIds.Add(item.Id);

            SaveDownloadsUnlocked();
            SaveQueuesUnlocked();
        }

        DiagnosticLogger.LogItem(item, "Manager",
            $"Eklendi | Url={item.Url} | FileName={item.FileName} | Video={item.IsVideoPage} | AudioOnly={item.AudioOnly} | " +
            $"Format={item.SelectedFormatSelector ?? "-"} | Conn={item.MaxConnections} | Referer={item.Referer ?? "-"} | " +
            $"Cookie={DiagnosticLogger.DescribeCookie(item.CookieHeader)}");

        DownloadAdded?.Invoke(item);

        if (startImmediately)
            StartDownload(item.Id);

        return item;
    }

    public bool StartDownload(string itemId)
    {
        DownloadItem? item;
        lock (_stateLock)
        {
            item = Items.FirstOrDefault(i => i.Id == itemId);
            if (item is null)
                return false;
            if (item.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging or DownloadStatus.Completed)
                return false;
        }

        if (_activeCts.ContainsKey(itemId))
            return false;

        var cts = new CancellationTokenSource();
        if (!_activeCts.TryAdd(itemId, cts))
        {
            cts.Dispose();
            return false;
        }

        var itemThrottler = _itemThrottlers.GetOrAdd(itemId, _ => new SpeedThrottler(item.SpeedLimitBytesPerSec));
        itemThrottler.BytesPerSecond = item.SpeedLimitBytesPerSec;

        _ = Task.Run(async () =>
        {
            void RelayLiveProgress(DownloadItem updated)
            {
                if (updated.Status is not (DownloadStatus.Paused or DownloadStatus.Completed or DownloadStatus.Error))
                    DownloadUpdated?.Invoke(updated);
            }

            Exception? engineException = null;
            string engineName = (item.IsVideoPage || VideoSiteService.IsKnownVideoSiteUrl(item.EffectiveUrl))
                ? "VideoSite"
                : ((item.IsHlsStream || item.EffectiveUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)) ? "HLS" : "Segmented");

            DiagnosticLogger.LogItem(item, "Manager",
                $"İndirme başlatılıyor | Engine={engineName} | Url={item.EffectiveUrl} | Conn={item.MaxConnections} | Fmt={item.SelectedFormatSelector ?? "-"}");

            try
            {
                if (engineName == "VideoSite")
                {
                    await _videoEngine.DownloadAsync(
                        item, Settings, _globalThrottler, itemThrottler,
                        RelayLiveProgress,
                        cts.Token).ConfigureAwait(false);
                }
                else if (engineName == "HLS")
                {
                    await _hlsEngine.DownloadAsync(
                        item, Settings, _globalThrottler, itemThrottler,
                        RelayLiveProgress,
                        cts.Token).ConfigureAwait(false);
                }
                else
                {
                    await _segmentedEngine.DownloadAsync(
                        item, Settings, _globalThrottler, itemThrottler,
                        RelayLiveProgress,
                        cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                item.Status = DownloadStatus.Paused;
                item.SpeedBytesPerSec = 0;
                DiagnosticLogger.LogItem(item, "Manager", "İndirme durduruldu (Cancelled).");
            }
            catch (Exception ex)
            {
                engineException = ex;
                item.Status = DownloadStatus.Error;
                item.SpeedBytesPerSec = 0;
                item.ErrorMessage = ex.Message;
                DiagnosticLogger.LogException("Manager", ex, item, "Motor beklenmeyen hata ile durdu");
            }
            finally
            {
                _activeCts.TryRemove(itemId, out _);
                cts.Dispose();
                if (item.Status == DownloadStatus.Error)
                    DiagnosticLogger.WriteFailureDump(item, Settings, engineException);
                else if (item.Status == DownloadStatus.Completed)
                    DiagnosticLogger.LogItem(item, "Manager", $"Tamamlandı | FileName={item.FileName} | Bytes={item.TotalBytes} | Sha256={item.Sha256 ?? "-"}");
                SaveDownloads();
                DownloadUpdated?.Invoke(item);

                if (item.Status == DownloadStatus.Completed)
                {
                    DownloadCompleted?.Invoke(item);
                    if (item.CompletionAction != PostCompletionAction.None)
                        CompletionActionRequested?.Invoke(item.CompletionAction, item.DestinationPath);
                }
            }
        });

        return true;
    }

    public void PauseDownload(string itemId)
    {
        if (_activeCts.TryGetValue(itemId, out var cts))
        {
            cts.Cancel();
            return;
        }

        var item = GetItem(itemId);
        if (item is not null && item.Status == DownloadStatus.Queued)
        {
            item.Status = DownloadStatus.Paused;
            item.SpeedBytesPerSec = 0;
            SaveDownloads();
            DownloadUpdated?.Invoke(item);
        }
    }

    public void PauseAll()
    {
        lock (_stateLock)
        {
            foreach (var q in Queues)
                q.IsRunning = false;
        }

        foreach (var kvp in _activeCts)
            kvp.Value.Cancel();

        lock (_stateLock)
        {
            foreach (var item in Items.Where(i => i.Status == DownloadStatus.Queued))
                item.Status = DownloadStatus.Paused;
            SaveDownloadsUnlocked();
        }
    }

    public void Redownload(string itemId)
    {
        PauseDownload(itemId);
        var item = GetItem(itemId);
        if (item is null) return;

        TryDeleteFile(item.TempPartPath);
        TryDeleteFile(item.TempPartPath + ".meta");
        var hlsDir = Path.Combine(Settings.TempDirectory, $"hls_{item.Id}");
        if (Directory.Exists(hlsDir))
            try { Directory.Delete(hlsDir, recursive: true); } catch { }
        var ytDir = Path.Combine(Settings.TempDirectory, $"yt_{item.Id}");
        if (Directory.Exists(ytDir))
            try { Directory.Delete(ytDir, recursive: true); } catch { }

        item.DownloadedBytes = 0;
        item.HlsCompletedSegments = 0;
        item.HlsTotalSegments = 0;
        item.Segments.Clear();
        item.Sha256 = null;
        item.Md5 = null;
        item.CompletedAt = null;
        item.ErrorMessage = null;
        item.Status = DownloadStatus.Queued;
        SaveDownloads();
        DownloadUpdated?.Invoke(item);
        StartDownload(item.Id);
    }

    public bool RefreshUrl(string itemId, string newUrl)
    {
        if (!Uri.TryCreate(newUrl.Trim(), UriKind.Absolute, out _))
            return false;

        var item = GetItem(itemId);
        if (item is null) return false;

        bool wasActive = _activeCts.ContainsKey(itemId);
        if (wasActive)
            PauseDownload(itemId);

        item.FinalUrl = newUrl.Trim();
        item.ETag = null;
        item.ErrorMessage = null;
        SaveDownloads();
        DownloadUpdated?.Invoke(item);

        if (wasActive)
            StartDownload(itemId);
        return true;
    }

    public void DeleteDownload(string itemId, bool deleteFromDisk = false)
    {
        if (_activeCts.TryRemove(itemId, out var cts))
            cts.Cancel();

        DownloadItem? removed;
        lock (_stateLock)
        {
            removed = Items.FirstOrDefault(i => i.Id == itemId);
            if (removed is null) return;

            Items.Remove(removed);
            foreach (var q in Queues)
                q.ItemIds.Remove(itemId);

            SaveDownloadsUnlocked();
            SaveQueuesUnlocked();
        }

        TryDeleteFile(removed.TempPartPath);
        TryDeleteFile(removed.TempPartPath + ".meta");
        var hlsDir = Path.Combine(Settings.TempDirectory, $"hls_{removed.Id}");
        if (Directory.Exists(hlsDir))
            try { Directory.Delete(hlsDir, recursive: true); } catch { }
        var ytDir = Path.Combine(Settings.TempDirectory, $"yt_{removed.Id}");
        if (Directory.Exists(ytDir))
            try { Directory.Delete(ytDir, recursive: true); } catch { }

        if (deleteFromDisk && File.Exists(removed.DestinationPath))
            TryDeleteFile(removed.DestinationPath);

        _itemThrottlers.TryRemove(itemId, out _);
        DownloadRemoved?.Invoke(removed);
    }

    public DownloadQueue CreateQueue(string name, int maxConcurrent = 3)
    {
        var q = new DownloadQueue
        {
            Name = name.Trim(),
            MaxConcurrent = Math.Clamp(maxConcurrent, 1, 10)
        };
        lock (_stateLock)
        {
            Queues.Add(q);
            SaveQueuesUnlocked();
        }
        return q;
    }

    public void DeleteQueue(string queueId)
    {
        if (queueId == "main") return;
        lock (_stateLock)
        {
            var q = Queues.FirstOrDefault(x => x.Id == queueId);
            if (q is null) return;
            var main = Queues.First(x => x.Id == "main");
            foreach (var id in q.ItemIds)
            {
                var item = Items.FirstOrDefault(i => i.Id == id);
                if (item is not null) item.QueueId = "main";
                if (!main.ItemIds.Contains(id)) main.ItemIds.Add(id);
            }
            Queues.Remove(q);
            SaveQueuesUnlocked();
            SaveDownloadsUnlocked();
        }
    }

    public void MoveItemToQueue(string itemId, string targetQueueId)
    {
        lock (_stateLock)
        {
            var item = Items.FirstOrDefault(i => i.Id == itemId);
            var target = Queues.FirstOrDefault(q => q.Id == targetQueueId);
            if (item is null || target is null) return;

            foreach (var q in Queues)
                q.ItemIds.Remove(itemId);
            target.ItemIds.Add(itemId);
            item.QueueId = target.Id;

            SaveQueuesUnlocked();
            SaveDownloadsUnlocked();
        }
    }

    public void StartQueue(string queueId)
    {
        lock (_stateLock)
        {
            var q = Queues.FirstOrDefault(x => x.Id == queueId);
            if (q is null) return;
            q.IsRunning = true;

            // Also move any Paused items in this queue back to Queued so the queue starts them
            foreach (var item in Items.Where(i => i.QueueId == queueId && i.Status == DownloadStatus.Paused))
                item.Status = DownloadStatus.Queued;
            SaveDownloadsUnlocked();
        }
    }

    public void StopQueue(string queueId)
    {
        List<string> toPause = [];
        lock (_stateLock)
        {
            var q = Queues.FirstOrDefault(x => x.Id == queueId);
            if (q is null) return;
            q.IsRunning = false;

            toPause = Items
                .Where(i => i.QueueId == queueId && i.Status is DownloadStatus.Downloading or DownloadStatus.Probing)
                .Select(i => i.Id)
                .ToList();
        }

        foreach (var id in toPause)
            PauseDownload(id);
    }

    public void SaveQueues()
    {
        lock (_stateLock) SaveQueuesUnlocked();
    }

    public void SaveDownloads()
    {
        lock (_stateLock) SaveDownloadsUnlocked();
    }

    public void RaiseExternalDownloadRequest(ExternalDownloadRequest request) =>
        ExternalDownloadRequested?.Invoke(request);

    public void RaiseExternalGrabRequest(ExternalGrabRequest request) =>
        ExternalGrabRequested?.Invoke(request);

    private async Task RunSchedulerLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var now = DateTime.Now;
                var toStart = new List<string>();
                var toStopQueues = new List<string>();
                var completedQueues = new List<DownloadQueue>();

                lock (_stateLock)
                {
                    foreach (var q in Queues)
                    {
                        if (q.ScheduleEnabled && q.ActiveDays.Contains(now.DayOfWeek))
                        {
                            var timeNow = now.TimeOfDay;
                            var diffStart = Math.Abs((timeNow - q.StartTime).TotalSeconds);
                            if (diffStart <= 2.0 &&
                                (!_lastScheduleTrigger.TryGetValue(q.Id + "_start", out var prevStart) || (now - prevStart).TotalMinutes >= 1))
                            {
                                _lastScheduleTrigger[q.Id + "_start"] = now;
                                q.IsRunning = true;
                                foreach (var item in Items.Where(i => i.QueueId == q.Id && i.Status == DownloadStatus.Paused))
                                    item.Status = DownloadStatus.Queued;
                            }

                            if (q.UseStopTime)
                            {
                                var diffStop = Math.Abs((timeNow - q.StopTime).TotalSeconds);
                                if (diffStop <= 2.0 &&
                                    (!_lastScheduleTrigger.TryGetValue(q.Id + "_stop", out var prevStop) || (now - prevStop).TotalMinutes >= 1))
                                {
                                    _lastScheduleTrigger[q.Id + "_stop"] = now;
                                    toStopQueues.Add(q.Id);
                                }
                            }
                        }

                        if (!q.IsRunning) continue;

                        var queueItems = q.ItemIds
                            .Select(id => Items.FirstOrDefault(i => i.Id == id))
                            .Where(i => i is not null)
                            .Cast<DownloadItem>()
                            .ToList();

                        int runningInQueue = queueItems.Count(i =>
                            i.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging);

                        var queuedItems = queueItems
                            .Where(i => i.Status == DownloadStatus.Queued && !_activeCts.ContainsKey(i.Id))
                            .ToList();

                        int slots = Math.Max(0, q.MaxConcurrent - runningInQueue);
                        foreach (var qi in queuedItems.Take(slots))
                            toStart.Add(qi.Id);

                        if (runningInQueue == 0 && queuedItems.Count == 0 && toStart.All(id => !queueItems.Any(qi => qi.Id == id)))
                        {
                            q.IsRunning = false;
                            completedQueues.Add(q);
                        }
                    }
                }

                foreach (var qId in toStopQueues)
                    StopQueue(qId);

                foreach (var itemId in toStart)
                    StartDownload(itemId);

                foreach (var cq in completedQueues)
                {
                    if (cq.CompletionAction != PostCompletionAction.None)
                        CompletionActionRequested?.Invoke(cq.CompletionAction, cq.Name);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void LoadState()
    {
        if (File.Exists(_settingsPath))
        {
            try
            {
                Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath), JsonOpts) ?? new AppSettings();
            }
            catch { Settings = new AppSettings(); }
        }
        else
        {
            Settings = new AppSettings();
            SaveSettingsUnlocked();
        }

        LocalizationService.CurrentLanguage = Settings.Language;
        _globalThrottler.BytesPerSecond = Settings.GlobalSpeedLimitKBps > 0 ? Settings.GlobalSpeedLimitKBps * 1024 : 0;

        if (File.Exists(_downloadsPath))
        {
            try
            {
                Items = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(_downloadsPath), JsonOpts) ?? [];
                foreach (var item in Items)
                {
                    if (item.Status is DownloadStatus.Downloading or DownloadStatus.Probing or DownloadStatus.Merging)
                        item.Status = DownloadStatus.Paused;
                    foreach (var s in item.Segments)
                    {
                        if (s.Status is SegmentStatus.Downloading or SegmentStatus.Connecting)
                            s.Status = SegmentStatus.Paused;
                    }
                }
            }
            catch { Items = []; }
        }

        if (File.Exists(_queuesPath))
        {
            try
            {
                Queues = JsonSerializer.Deserialize<List<DownloadQueue>>(File.ReadAllText(_queuesPath), JsonOpts) ?? [];
            }
            catch { Queues = []; }
        }

        if (!Queues.Any(q => q.Id == "main"))
        {
            Queues.Insert(0, new DownloadQueue
            {
                Id = "main",
                Name = "Ana İndirme Kuyruğu",
                MaxConcurrent = 3
            });
            SaveQueuesUnlocked();
        }
    }

    private void SaveDownloadsUnlocked() => AtomicWriteJson(_downloadsPath, Items);
    private void SaveQueuesUnlocked() => AtomicWriteJson(_queuesPath, Queues);
    private void SaveSettingsUnlocked() => AtomicWriteJson(_settingsPath, Settings);

    private static void AtomicWriteJson<T>(string path, T data)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private static string GuessFileNameFromUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u))
        {
            var seg = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (!string.IsNullOrWhiteSpace(seg))
            {
                try { seg = Uri.UnescapeDataString(seg); } catch { }
                return CategoryClassifier.SanitizeFileName(seg);
            }
        }
        return "download.bin";
    }

    private static void TryDeleteFile(string path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        await _schedulerCts.CancelAsync().ConfigureAwait(false);
        PauseAll();
        try { await _schedulerTask.ConfigureAwait(false); } catch { }
        _schedulerCts.Dispose();
    }
}
