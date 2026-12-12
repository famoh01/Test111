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
    // Private gate: locking on the Stopwatch instance itself would let unrelated code
    // (or another limiter sharing the instance) deadlock us.
    private readonly object _gate = new();
    private double _allowedBytes;
    private long _lastTicks;

    public BandwidthLimiter(int? kbps)
    {
        _bytesPerSecond = kbps is > 0 ? kbps.Value * 1024L : 0;
        _lastTicks = _clock.ElapsedTicks;
        _allowedBytes = 0;
    }

    public bool Enabled => _bytesPerSecond > 0;

    /// <summary>Records bytes transferred and waits until the bucket can pay for them.</summary>
    public async Task ConsumeAsync(int bytes, CancellationToken ct)
    {
        if (!Enabled || bytes <= 0) return;

        // The bucket must be able to hold one whole chunk. The downloader reads in 256 KB blocks,
        // so with a limit of "one second of budget" any setting below 256 KB/s would never be able
        // to pay for a single block and the transfer would wait forever (this actually shipped and
        // hung the throttle test). Capacity is therefore max(one second, one chunk).
        var capacity = Math.Max(_bytesPerSecond, bytes);

        // The charge is applied exactly once. Subtracting inside the wait loop would deepen the
        // deficit on every pass and never converge, so the loop only waits for the shortfall.
        while (true)
        {
            double waitSeconds;
            lock (_gate)
            {
                var now = _clock.ElapsedTicks;
                var elapsed = (now - _lastTicks) / (double)Stopwatch.Frequency;
                _lastTicks = now;
                _allowedBytes = Math.Min(capacity, _allowedBytes + elapsed * _bytesPerSecond);

                if (_allowedBytes >= bytes)
                {
                    _allowedBytes -= bytes;
                    return;
                }

                waitSeconds = (bytes - _allowedBytes) / (double)_bytesPerSecond;
            }

            ct.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(waitSeconds, 0.5)), ct).ConfigureAwait(false);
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
