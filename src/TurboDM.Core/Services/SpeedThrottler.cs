namespace TurboDM.Core.Services;

/// <summary>
/// Thread-safe asynchronous token-bucket bandwidth throttler.
/// Supports updating the bytes/sec cap at runtime (0 = unlimited).
/// </summary>
public sealed class SpeedThrottler
{
    private readonly Lock _lock = new();
    private long _bytesPerSecond;
    private double _availableTokens;
    private long _lastTicks;

    public SpeedThrottler(long bytesPerSecond = 0)
    {
        _bytesPerSecond = Math.Max(0, bytesPerSecond);
        _lastTicks = Environment.TickCount64;
        _availableTokens = _bytesPerSecond > 0 ? Math.Min(_bytesPerSecond, 64 * 1024) : 0;
    }

    public long BytesPerSecond
    {
        get => Interlocked.Read(ref _bytesPerSecond);
        set
        {
            var clamped = Math.Max(0, value);
            lock (_lock)
            {
                _bytesPerSecond = clamped;
                _lastTicks = Environment.TickCount64;
                _availableTokens = clamped > 0 ? Math.Min(clamped * 0.25, 64 * 1024) : 0;
            }
        }
    }

    public async ValueTask ThrottleAsync(int byteCount, CancellationToken ct)
    {
        if (byteCount <= 0)
            return;

        while (!ct.IsCancellationRequested)
        {
            var rate = Interlocked.Read(ref _bytesPerSecond);
            if (rate <= 0)
                return;

            int delayMs = 0;
            lock (_lock)
            {
                rate = _bytesPerSecond;
                if (rate <= 0)
                    return;

                long now = Environment.TickCount64;
                long elapsedMs = Math.Max(0, now - _lastTicks);
                if (elapsedMs > 0)
                {
                    _availableTokens = Math.Min(rate, _availableTokens + (rate * elapsedMs / 1000.0));
                    _lastTicks = now;
                }

                if (_availableTokens >= byteCount || _availableTokens >= rate * 0.5)
                {
                    _availableTokens -= byteCount;
                    return;
                }

                double deficit = byteCount - _availableTokens;
                delayMs = (int)Math.Clamp(Math.Ceiling(deficit / rate * 1000.0), 5, 250);
            }

            await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }
    }
}
