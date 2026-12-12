using LC.Core.Networking;
using Xunit;
using Xunit.Abstractions;

namespace LC.Core.Tests;

public class LimiterProbe
{
    private readonly ITestOutputHelper _out;
    public LimiterProbe(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task ThrottleWithNoHttpAtAll()
    {
        var limiter = new BandwidthLimiter(100);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long total = 0;
        while (total < 150_000)
        {
            await limiter.ConsumeAsync(4096, CancellationToken.None);
            total += 4096;
        }
        _out.WriteLine($"throttled 150KB in {sw.ElapsedMilliseconds} ms (expect >= ~1200 ms)");
        Assert.True(sw.ElapsedMilliseconds >= 900, $"limiter did not throttle: {sw.ElapsedMilliseconds} ms");
    }
}
