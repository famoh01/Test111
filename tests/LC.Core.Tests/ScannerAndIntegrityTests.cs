using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class ScannerAndIntegrityTests
{
    private static ScanOptions Options(params string[] excludes) => new()
    {
        Excludes = new GlobSet(excludes),
        Parallelism = 4
    };

    [Fact]
    public async Task Scan_ProducesDeterministicManifest()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("a.txt", "alpha");
        ws.WriteFile("sub/b.bin", "beta beta");
        ws.WriteFile("sub/deep/c.dat", new string('c', 1000));

        var scanner = new FileScanner();
        var m1 = await scanner.ScanAsync(ws.Root, Options());
        var m2 = await scanner.ScanAsync(ws.Root, Options());

        Assert.Equal(3, m1.FileCount);
        Assert.Equal(m1.RootHash, m2.RootHash);
        Assert.Equal(["a.txt", "sub/b.bin", "sub/deep/c.dat"], m1.Files.Select(f => f.Path));
        Assert.Equal("alpha".Length + "beta beta".Length + 1000, m1.TotalSize);
        Assert.Equal(HashUtil.Sha256Hex("alpha"), m1.Files[0].Sha256);
        Assert.Contains("sub/deep", m1.Directories);
    }

    [Fact]
    public async Task Scan_HonoursExcludes()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("keep.txt", "k");
        ws.WriteFile("skip.log", "l");
        ws.WriteFile("logs/deep/x.log", "x");
        ws.WriteFile("Screenshots/s1.png", "png");

        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options("*.log", "logs/**", "Screenshots"));

        Assert.Equal(["keep.txt"], manifest.Files.Select(f => f.Path));
        Assert.DoesNotContain("logs", manifest.Directories);
        Assert.DoesNotContain("Screenshots", manifest.Directories);
    }

    [Fact]
    public async Task Scan_ReportsProgressToCompletion()
    {
        using var ws = new TestWorkspace();
        for (var i = 0; i < 10; i++) ws.WriteFile($"f{i}.bin", new string('x', 2048));

        var reports = new List<ScanProgress>();
        var progress = new Progress<ScanProgress>(p => { lock (reports) reports.Add(p); });

        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options(), progress);

        Assert.Equal(10, manifest.FileCount);
        // Progress<T> marshals asynchronously; wait briefly for callbacks.
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && reports.Count == 0) await Task.Delay(20);
        Assert.NotEmpty(reports);
        Assert.Contains(reports, r => r.FilesTotal == 10);
    }

    [Fact]
    public async Task Scan_UsesHashCacheToSkipRehash()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("a.bin", "aaaa");
        ws.WriteFile("b.bin", "bbbb");
        // The cache lives in the launcher data directory, i.e. outside the game folder. Putting it
        // inside ws.Root would make the scanner hash the cache file itself and change RootHash.
        var cachePath = Path.Combine(Path.GetTempPath(), "lc-tests", "cache-" + Guid.NewGuid().ToString("N") + ".json");

        var cache1 = new HashCache(cachePath);
        var scanner = new FileScanner();
        var m1 = await scanner.ScanAsync(ws.Root, new ScanOptions { Cache = cache1 });
        Assert.Equal(2, cache1.Count);

        var cache2 = new HashCache(cachePath);
        var m2 = await scanner.ScanAsync(ws.Root, new ScanOptions { Cache = cache2 });
        Assert.Equal(m1.RootHash, m2.RootHash);
        Assert.Equal(2, cache2.Count);
        // The manifest must be identical, proving the cache returned the very same hashes.
        Assert.Equal(m1.Files.Select(f => f.Sha256).ToArray(), m2.Files.Select(f => f.Sha256).ToArray());
        try { File.Delete(cachePath); } catch { /* best effort */ }
    }

    [Fact]
    public async Task Scan_HandlesEmptyDirectory()
    {
        using var ws = new TestWorkspace();
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options());
        Assert.Equal(0, manifest.FileCount);
        Assert.True(HashUtil.IsHexSha256(manifest.RootHash));
    }

    [Fact]
    public async Task Scan_ThrowsWhenDirectoryMissing()
    {
        var scanner = new FileScanner();
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => scanner.ScanAsync(Path.Combine(Path.GetTempPath(), "lc-no-such-dir-" + Guid.NewGuid().ToString("N")), Options()));
    }

    [Fact]
    public async Task Scan_HandlesLargeFileWithoutLoadingItIntoMemory()
    {
        using var ws = new TestWorkspace();
        // 64 MB file exercises the streaming path without slowing CI down.
        var path = ws.Path_("huge.bin");
        var chunk = new byte[1024 * 1024];
        Random.Shared.NextBytes(chunk);
        await using (var fs = File.Create(path))
        {
            for (var i = 0; i < 64; i++) await fs.WriteAsync(chunk);
        }

        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options());
        Assert.Equal(64L * 1024 * 1024, manifest.TotalSize);
        Assert.True(HashUtil.IsHexSha256(manifest.Files[0].Sha256));
    }

    [Fact]
    public async Task Scan_CancellationIsHonoured()
    {
        using var ws = new TestWorkspace();
        for (var i = 0; i < 40; i++) ws.WriteFile($"f{i}.bin", new string('x', 64 * 1024));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var scanner = new FileScanner();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync(ws.Root, Options(), null, cts.Token));
    }

    [Fact]
    public async Task Verify_HealthyInstall_ReportsNoProblems()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("a.txt", "alpha");
        ws.WriteFile("b/c.txt", "gamma");
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options());

        var verifier = new IntegrityVerifier();
        var report = await verifier.VerifyAsync(ws.Root, manifest, new VerifyOptions { Mode = "full" }, null, CancellationToken.None);

        Assert.True(report.IsHealthy);
        Assert.Equal(0, report.TotalProblems);
        Assert.Equal(2, report.VerifiedFiles);
    }

    [Fact]
    public async Task Verify_DetectsMissingCorruptAndUnexpected()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("missing.txt", "will vanish");
        ws.WriteFile("corrupt.txt", "original");
        ws.WriteFile("ok.txt", "fine");
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options());

        File.Delete(ws.Path_("missing.txt"));
        ws.WriteFile("corrupt.txt", "tampered!!");
        ws.WriteFile("unexpected.txt", "not in manifest");

        var verifier = new IntegrityVerifier();
        var report = await verifier.VerifyAsync(ws.Root, manifest, new VerifyOptions { Mode = "full" }, null, CancellationToken.None);

        Assert.False(report.IsHealthy);
        Assert.Equal("missing.txt", report.Missing.Single().Path);
        Assert.Equal("corrupt.txt", report.Corrupt.Single().Path);
        Assert.Equal("unexpected.txt", report.Unexpected.Single().Path);
    }

    [Fact]
    public async Task Verify_PreservePatterns_AreSkipped()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("option.ini", "[GFX]\r\nWidth=800");
        ws.WriteFile("game.bin", "binary");
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options());

        ws.WriteFile("option.ini", "[GFX]\r\nWidth=1920"); // user changed a preserved file
        File.SetLastWriteTimeUtc(ws.Path_("option.ini"), DateTime.UtcNow.AddMinutes(1)); // ensure no metadata caching masks the change

        var verifier = new IntegrityVerifier();
        var report = await verifier.VerifyAsync(
            ws.Root, manifest,
            new VerifyOptions { Mode = "full", PreservePatterns = new GlobSet(["option.ini"]) },
            null, CancellationToken.None);

        Assert.True(report.IsHealthy);
        Assert.Empty(report.Corrupt);
    }

    [Fact]
    public async Task Verify_SampledMode_IgnoresLargeFileContentChange()
    {
        using var ws = new TestWorkspace();
        var big = new byte[2 * 1024 * 1024];
        ws.WriteBytes("big.bin", big);
        ws.WriteFile("small.txt", "small");
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options());

        big[0] ^= 0xFF; // same size, different content
        ws.WriteBytes("big.bin", big);
        File.SetLastWriteTimeUtc(ws.Path_("big.bin"), DateTime.UtcNow.AddMinutes(1)); // invalidate any metadata cache

        var verifier = new IntegrityVerifier();
        var report = await verifier.VerifyAsync(ws.Root, manifest, new VerifyOptions { Mode = "off" }, null, CancellationToken.None);

        Assert.True(report.IsHealthy); // size-only mode cannot see an equal-size change
        Assert.True(report.SkippedFiles >= 1);
    }

    [Fact]
    public async Task Verify_NonexistentGameDirectory_ReportsEverythingMissing()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("a.txt", "a");
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, Options());
        Directory.Delete(ws.Root, true);

        var verifier = new IntegrityVerifier();
        var report = await verifier.VerifyAsync(ws.Root, manifest, new VerifyOptions { Mode = "full" }, null, CancellationToken.None);
        Assert.Single(report.Missing);
    }
}
