using System.Diagnostics;

namespace LC.Core.Networking;

/// <summary>
/// Token-bucket style throttle shared by all download workers. A null/zero limit disables it.
/// The limiter is intentionally simple: it sleeps the shortfall after each chunk instead of
/// scheduling, which keeps downstream latency low for the launcher's use case.
/// </summary>
public sealed class BandwidthLimiter
{
    private readonly long _bytesPerSecond;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _allowedBytes;
    private long _lastTicks;

    public BandwidthLimiter(int? kbps)
    {
        _bytesPerSecond = kbps is > 0 ? kbps.Value * 1024L : 0;
        _lastTicks = _clock.ElapsedTicks;
        _allowedBytes = 0;
    }

    public bool Enabled => _bytesPerSecond > 0;

    /// <summary>Records bytes transferred and waits if the bucket is empty.</summary>
    public async Task ConsumeAsync(int bytes, CancellationToken ct)
    {
        if (!Enabled) return;

        while (true)
        {
            double waitSeconds;
            lock (_clock)
            {
                var now = _clock.ElapsedTicks;
                var elapsed = (now - _lastTicks) / (double)Stopwatch.Frequency;
                _lastTicks = now;
                _allowedBytes = Math.Min(_bytesPerSecond, _allowedBytes + elapsed * _bytesPerSecond);
                _allowedBytes -= bytes;
                if (_allowedBytes >= 0) return;
                waitSeconds = -_allowedBytes / (double)_bytesPerSecond;
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(waitSeconds, 1.0)), ct).ConfigureAwait(false);
        }
    }
}

/// <summary>Tracks instantaneous throughput with an exponential moving average.</summary>
public sealed class ThroughputMeter
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastBytes;
    private double _lastSeconds;
    private double _rate;

    public double BytesPerSecond => _rate;

    public void Update(long totalBytes)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = now - _lastSeconds;
        if (dt < 0.2) return;
        var delta = totalBytes - _lastBytes;
        var instant = delta / dt;
        _rate = _rate <= 0 ? instant : _rate * 0.75 + instant * 0.25;
        _lastBytes = totalBytes;
        _lastSeconds = now;
    }

    public void Reset()
    {
        _lastBytes = 0;
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        _rate = 0;
    }
}
