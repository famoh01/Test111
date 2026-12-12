using LC.Core.Models;
using LC.Core.Networking;
using LC.Core.Util;
using Xunit;
using Xunit.Abstractions;

namespace LC.Core.Tests;

public class LimiterProbe
{
    private readonly ITestOutputHelper _out;
    public LimiterProbe(ITestOutputHelper output) => _out = output;

    private static NetworkOptions FastOptions(int retries = 2) => new()
    {
        RequestTimeoutSeconds = 15,
        MaxRetries = retries,
        ParallelDownloads = 3,
        UseSystemProxy = false
    };

    [Fact]
    public async Task DownloadThroughManager_WithLimiterAndWatchdog()
    {
        using var ws = new TestWorkspace();
        var data = new byte[150_000];
        new Random(30).NextBytes(data);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);
        _out.WriteLine($"server on {server.BaseUrl}");

        var options = FastOptions();
        options.BandwidthLimitKbps = 100;
        using var dm = DownloadManager.Create(options);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", ws.Path_("out/f.bin"), HashUtil.Sha256Hex(data), null, CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(20));
            _out.WriteLine($"download finished in {sw.ElapsedMilliseconds} ms");
        }
        catch (TimeoutException)
        {
            _out.WriteLine($"HUNG: still running after {sw.ElapsedMilliseconds} ms; part size = {new FileInfo(ws.Path_("out/f.bin.part")).Length}");
            throw;
        }
    }

    [Fact]
    public async Task DownloadThroughManager_WithoutLimiter_Control()
    {
        using var ws = new TestWorkspace();
        var data = new byte[150_000];
        new Random(31).NextBytes(data);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        using var dm = DownloadManager.Create(FastOptions());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", ws.Path_("out/f.bin"), HashUtil.Sha256Hex(data), null, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(20));
        _out.WriteLine($"control download finished in {sw.ElapsedMilliseconds} ms");
    }
}
