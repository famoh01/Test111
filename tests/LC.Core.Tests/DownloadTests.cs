using LC.Core.Models;
using LC.Core.Networking;
using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class DownloadTests
{
    private static byte[] MakeData(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static NetworkOptions FastOptions(int retries = 2) => new()
    {
        RequestTimeoutSeconds = 15,
        MaxRetries = retries,
        ParallelDownloads = 3,
        UseSystemProxy = false
    };

    [Fact]
    public async Task Download_VerifiesHashAndWritesAtomically()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(300_000, 1);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        using var dm = DownloadManager.Create(FastOptions());
        var dest = ws.Path_("out", "file.bin");
        var result = await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", dest, HashUtil.Sha256Hex(data), null, CancellationToken.None);

        Assert.False(result.WasAlreadyPresent);
        Assert.Equal(data, await File.ReadAllBytesAsync(dest));
        Assert.False(File.Exists(dest + ".part"));
    }

    [Fact]
    public async Task Download_CorruptHashIsRejectedAndNotPromoted()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(100_000, 2);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        using var dm = DownloadManager.Create(FastOptions());
        var dest = ws.Path_("out", "file.bin");
        var ex = await Assert.ThrowsAsync<DownloadException>(() =>
            dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", dest, new string('a', 64), null, CancellationToken.None));

        Assert.Contains("Hash mismatch", ex.Message);
        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task Download_ExistingCorrectFile_IsSkipped()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(50_000, 3);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        var dest = ws.WriteBytes("out/file.bin", data);
        using var dm = DownloadManager.Create(FastOptions());
        var result = await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", dest, HashUtil.Sha256Hex(data), null, CancellationToken.None);

        Assert.True(result.WasAlreadyPresent);
        Assert.Equal(0, server.RequestCount);
    }

    [Fact]
    public async Task Download_ResumesFromPartialFile()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(400_000, 4);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        // Simulate an interrupted download: the first 150 KB are already on disk.
        var dest = ws.Path_("out", "file.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        await File.WriteAllBytesAsync(dest + ".part", data[..150_000]);

        using var dm = DownloadManager.Create(FastOptions());
        await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", dest, HashUtil.Sha256Hex(data), null, CancellationToken.None);

        Assert.True(server.RangeRequestCount >= 1, "resume must issue a Range request");
        Assert.Equal(data, await File.ReadAllBytesAsync(dest));
    }

    [Fact]
    public async Task Download_RetriesTransientServerFailures()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(20_000, 5);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root) { FailFirstNRequests = 2 };

        using var dm = DownloadManager.Create(FastOptions(retries: 3));
        var dest = ws.Path_("out", "file.bin");
        await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", dest, HashUtil.Sha256Hex(data), null, CancellationToken.None);

        Assert.True(server.RequestCount >= 3);
        Assert.Equal(data, await File.ReadAllBytesAsync(dest));
    }

    [Fact]
    public async Task Download_MissingFile_Throws()
    {
        using var ws = new TestWorkspace();
        await using var server = new SamplePatchServer(ws.Root);
        using var dm = DownloadManager.Create(FastOptions(retries: 0));
        await Assert.ThrowsAsync<DownloadException>(() =>
            dm.DownloadFileAsync(server.BaseUrl + "nope.bin", ws.Path_("x.bin"), null, null, CancellationToken.None));
    }

    [Fact]
    public async Task Download_ProgressIsReportedMonotonically()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(600_000, 6);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        var reports = new List<DownloadProgress>();
        var gate = new object();
        var progress = new Progress<DownloadProgress>(p => { lock (gate) reports.Add(p); });

        using var dm = DownloadManager.Create(FastOptions());
        await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", ws.Path_("out/f.bin"), HashUtil.Sha256Hex(data), progress, CancellationToken.None);
        await Task.Delay(200);

        lock (gate)
        {
            Assert.NotEmpty(reports);
            var bytes = reports.Select(r => r.BytesReceived).ToList();
            Assert.Equal(bytes.OrderBy(b => b), bytes);
            Assert.Equal(data.Length, reports[^1].BytesReceived);
        }
    }

    [Fact]
    public async Task DownloadMany_RunsInParallelAndAggregates()
    {
        using var ws = new TestWorkspace();
        var files = new List<(string Url, string Destination, string? Sha256, long Size, string DisplayName)>();
        var expected = new Dictionary<string, byte[]>();
        for (var i = 0; i < 5; i++)
        {
            var data = MakeData(200_000, 10 + i);
            ws.WriteBytes($"srv/f{i}.bin", data);
            expected[$"f{i}.bin"] = data;
            files.Add((null!, ws.Path_("out", $"f{i}.bin"), HashUtil.Sha256Hex(data), data.Length, $"f{i}.bin"));
        }
        await using var server = new SamplePatchServer(ws.Root);
        files = files.Select((f, i) => (server.BaseUrl + $"srv/f{i}.bin", f.Destination, f.Sha256, f.Size, f.DisplayName)).ToList();

        using var dm = DownloadManager.Create(FastOptions());
        var results = await dm.DownloadManyAsync(files, null, CancellationToken.None);

        Assert.Equal(5, results.Count);
        foreach (var (name, data) in expected)
        {
            Assert.Equal(data, await File.ReadAllBytesAsync(ws.Path_("out", name)));
        }
    }

    [Fact]
    public async Task DownloadMany_PropagatesFailureAsAggregate()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(1000, 20);
        ws.WriteBytes("srv/ok.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        var files = new List<(string, string, string?, long, string)>
        {
            (server.BaseUrl + "srv/ok.bin", ws.Path_("out/ok.bin"), HashUtil.Sha256Hex(data), data.Length, "ok.bin"),
            (server.BaseUrl + "srv/missing.bin", ws.Path_("out/missing.bin"), null, 10, "missing.bin")
        };

        using var dm = DownloadManager.Create(FastOptions(retries: 1));
        var ex = await Assert.ThrowsAsync<AggregateException>(() => dm.DownloadManyAsync(files, null, CancellationToken.None));
        Assert.Single(ex.InnerExceptions);
    }

    [Fact]
    public async Task GetString_ReturnsJsonAndRejectsOversizedResponses()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("srv/release.json", "{\"ok\":true}");
        ws.WriteFile("srv/big.json", new string('x', 100_000));
        await using var server = new SamplePatchServer(ws.Root);

        using var dm = DownloadManager.Create(FastOptions());
        Assert.Equal("{\"ok\":true}", await dm.GetStringAsync(server.BaseUrl + "srv/release.json"));
        await Assert.ThrowsAnyAsync<Exception>(() => dm.GetStringAsync(server.BaseUrl + "srv/big.json", maxBytes: 1000));
    }

    [Fact]
    public async Task PlayPauseResume_RespectsBandwidthLimiter()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(150_000, 30);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        // 100 KB/s limit: a 150 KB file must take at least ~1 second.
        var options = FastOptions();
        options.BandwidthLimitKbps = 100;
        using var dm = DownloadManager.Create(options);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", ws.Path_("out/f.bin"), HashUtil.Sha256Hex(data), null, CancellationToken.None);
        sw.Stop();

        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(900), $"expected throttling, took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task BandwidthLimiter_ChunkLargerThanOneSecondOfBudget_DoesNotHang()
    {
        // Regression: the bucket was capped at one second of budget, so a 256 KB read block could
        // never be paid for at a 100 KB/s limit and ConsumeAsync span forever.
        var limiter = new BandwidthLimiter(100); // 100 KB/s
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await limiter.ConsumeAsync(256 * 1024, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        sw.Stop();
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(1500), $"256 KB at 100 KB/s should take ~2.5 s, took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Cancellation_LeavesPartFileForResume()
    {
        using var ws = new TestWorkspace();
        var data = MakeData(2_000_000, 31);
        ws.WriteBytes("srv/file.bin", data);
        await using var server = new SamplePatchServer(ws.Root);

        var options = FastOptions(retries: 1);
        options.BandwidthLimitKbps = 200; // slow enough to cancel mid-flight
        using var dm = DownloadManager.Create(options);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        var dest = ws.Path_("out", "f.bin");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            dm.DownloadFileAsync(server.BaseUrl + "srv/file.bin", dest, HashUtil.Sha256Hex(data), null, cts.Token));

        Assert.False(File.Exists(dest));
        Assert.True(File.Exists(dest + ".part"), "partial file should remain for resume");
    }
}
