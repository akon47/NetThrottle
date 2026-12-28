using System.Diagnostics;

namespace NetThrottle.Core.RateLimiting;

/// <summary>
/// Classic token-bucket rate limiter. Tokens represent bytes. Refills
/// continuously at <see cref="RatePerSec"/> up to a burst capacity.
///
/// Thread-safe. Designed to be called from the packet pumps: ask
/// <see cref="TryReserve"/> for each packet and release it after the returned delay.
/// </summary>
public sealed class TokenBucket
{
    private const double MaxQueueSeconds = 2;
    private const long MinQueueBytes = 128 * 1024;

    private readonly object _gate = new();
    private double _tokens;
    private long _lastTicks;

    public TokenBucket(long ratePerSec, double burstSeconds = 0.25)
    {
        RatePerSec = ratePerSec;
        BurstSeconds = burstSeconds;
        _tokens = Capacity;
        _lastTicks = Stopwatch.GetTimestamp();
    }

    /// <summary>Refill rate in tokens (bytes) per second.</summary>
    public long RatePerSec { get; private set; }

    /// <summary>How many seconds worth of traffic can burst at once.</summary>
    public double BurstSeconds { get; private set; }

    /// <summary>Maximum tokens the bucket can hold.</summary>
    public double Capacity => Math.Max(RatePerSec * BurstSeconds, 1);

    /// <summary>
    /// How many bytes may wait at most. A sender that slows down when it has to wait (TCP)
    /// stays far below; one that does not (a UDP stream above the limit) would otherwise fill
    /// the memory and be played back minutes late.
    /// </summary>
    public double QueueLimit => Math.Max(RatePerSec * MaxQueueSeconds, MinQueueBytes);

    public void UpdateRate(long ratePerSec)
    {
        lock (_gate)
        {
            Refill();
            RatePerSec = ratePerSec;
            if (_tokens > Capacity) _tokens = Capacity;
        }
    }

    /// <summary>
    /// Books <paramref name="bytes"/>, letting the bucket go negative, and returns how long to
    /// hold the packet back so the average rate is honored. This models a shaping queue:
    /// packets are spread out in time, and refused (false) only when <see cref="QueueLimit"/>
    /// bytes are waiting already.
    /// </summary>
    public bool TryReserve(long bytes, out TimeSpan delay)
    {
        lock (_gate)
        {
            Refill();
            delay = TimeSpan.Zero;
            if (RatePerSec <= 0) return true;
            if (_tokens < 0 && bytes - _tokens > QueueLimit) return false;

            _tokens -= bytes;
            if (_tokens < 0) delay = TimeSpan.FromSeconds(-_tokens / RatePerSec);
            return true;
        }
    }

    private void Refill()
    {
        long now = Stopwatch.GetTimestamp();
        double elapsed = (now - _lastTicks) / (double)Stopwatch.Frequency;
        _lastTicks = now;
        _tokens = Math.Min(Capacity, _tokens + elapsed * RatePerSec);
    }
}
