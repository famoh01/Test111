using System.IO.Compression;
using System.Text.Json;
using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class PackagerTests
{
    private static async Task<(Manifest v1, Manifest v2)> BuildTwoVersions(TestWorkspace ws)
    {
        ws.WriteFile("data/keep.bin", "unchanged content");
        ws.WriteFile("data/modify.bin", "version one");
        ws.WriteFile("data/delete.bin", "will be deleted");
        ws.WriteFile("data/old_name.bin", "old");

        var scanner = new FileScanner();
        var v1 = await scanner.ScanAsync(ws.Root, new ScanOptions { Version = "1.0.0" });

        ws.WriteFile("data/modify.bin", "version two - changed!");
        File.Delete(ws.Path_("data/delete.bin"));
        ws.WriteFile("data/new_file.bin", "brand new file");
        ws.WriteFile("data/old_name.bin", "old"); // same content, no change

        var v2 = await scanner.ScanAsync(ws.Root, new ScanOptions { Version = "1.1.0" });
        return (v1, v2);
    }

    [Fact]
    public async Task Packager_ProducesVolumeWithExpectedEntriesAndMetadata()
    {
        using var ws = new TestWorkspace();
        var (v1, v2) = await BuildTwoVersions(ws);
        var diff = ManifestComparer.Compare(v1, v2);
        var outDir = ws.Path_("out");

        var packager = new PatchPackager(ws.Root);
        var result = await packager.BuildAsync(diff, v2, outDir, new PackOptions { FromVersion = "1.0.0", ToVersion = "1.1.0" }, null, CancellationToken.None);

        Assert.Single(result.Volumes);
        var volume = result.Volumes[0];
        Assert.True(File.Exists(volume.FilePath));
        Assert.Equal(HashUtil.Sha256File(volume.FilePath), volume.Sha256);
        Assert.True(volume.Size > 0);

        using var zip = ZipFile.OpenRead(volume.FilePath);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("patch.json", names);
        Assert.Contains("data/modify.bin", names);
        Assert.Contains("data/new_file.bin", names);
        Assert.DoesNotContain("data/keep.bin", names);
        Assert.DoesNotContain("data/delete.bin", names);

        var patchEntry = zip.GetEntry("patch.json")!;
        using var reader = new StreamReader(patchEntry.Open());
        var package = JsonSerializer.Deserialize<PatchPackage>(await reader.ReadToEndAsync(), JsonSerializerOptionsFactory.Compact)!;
        Assert.Equal("1.0.0", package.FromVersion);
        Assert.Equal("1.1.0", package.ToVersion);
        Assert.Equal(2, package.WriteFiles.Count);
        Assert.Contains("data/delete.bin", package.DeleteFiles);
    }

    [Fact]
    public async Task Packager_SplitsIntoMultipleVolumes()
    {
        using var ws = new TestWorkspace();
        for (var i = 0; i < 6; i++)
        {
            var data = new byte[300 * 1024];
            new Random(i).NextBytes(data);
            ws.WriteBytes($"big/f{i}.bin", data);
        }
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(ws.Root, new ScanOptions { Version = "2.0.0" });
        var diff = ManifestComparer.Compare(null, manifest);

        var packager = new PatchPackager(ws.Root);
        var result = await packager.BuildAsync(diff, manifest, ws.Path_("out"), new PackOptions { VolumeSizeBytes = 700 * 1024, ToVersion = "2.0.0" }, null, CancellationToken.None);

        Assert.True(result.Volumes.Count >= 3, $"expected >=3 volumes, got {result.Volumes.Count}");
        var allEntries = new List<string>();
        foreach (var v in result.Volumes)
        {
            using var zip = ZipFile.OpenRead(v.FilePath);
            allEntries.AddRange(zip.Entries.Select(e => e.FullName));
        }
        for (var i = 0; i < 6; i++) Assert.Contains($"big/f{i}.bin", allEntries);
    }

    [Fact]
    public async Task Packager_DeletionOnlyRelease_StillProducesVolume()
    {
        using var ws = new TestWorkspace();
        ws.WriteFile("gone.txt", "x");
        ws.WriteFile("stay.txt", "y");
        var scanner = new FileScanner();
        var v1 = await scanner.ScanAsync(ws.Root, new ScanOptions());
        File.Delete(ws.Path_("gone.txt"));
        var v2 = await scanner.ScanAsync(ws.Root, new ScanOptions());
        var diff = ManifestComparer.Compare(v1, v2);

        var packager = new PatchPackager(ws.Root);
        var result = await packager.BuildAsync(diff, v2, ws.Path_("out"), new PackOptions { ToVersion = "1.0.0" }, null, CancellationToken.None);

        Assert.Single(result.Volumes);
        using var zip = ZipFile.OpenRead(result.Volumes[0].FilePath);
        using var reader = new StreamReader(zip.GetEntry("patch.json")!.Open());
        var package = JsonSerializer.Deserialize<PatchPackage>(await reader.ReadToEndAsync(), JsonSerializerOptionsFactory.Compact)!;
        Assert.Empty(package.WriteFiles);
        Assert.Contains("gone.txt", package.DeleteFiles);
    }

    [Fact]
    public async Task Packager_EmbedsDeltaForModifiedLargeFile()
    {
        using var ws = new TestWorkspace();
        var data = new byte[2 * 1024 * 1024];
        new Random(5).NextBytes(data);
        ws.WriteBytes("pack/data.bin", data);
        var scanner = new FileScanner();
        var v1 = await scanner.ScanAsync(ws.Root, new ScanOptions());

        var changed = (byte[])data.Clone();
        for (var i = 0; i < 50; i++) changed[i * 1000] ^= 0xFF;
        ws.WriteBytes("pack/data.bin", changed);
        var v2 = await scanner.ScanAsync(ws.Root, new ScanOptions());
        var diff = ManifestComparer.Compare(v1, v2);

        var packager = new PatchPackager(ws.Root);
        var result = await packager.BuildAsync(
            diff, v2, ws.Path_("out"),
            new PackOptions { ToVersion = "3.0.0", PreviousGameDirectory = ws.Root },
            null, CancellationToken.None);

        Assert.Equal(1, result.DeltaCount);
        using var zip = ZipFile.OpenRead(result.Volumes[0].FilePath);
        Assert.Contains(zip.Entries, e => e.FullName.StartsWith(".deltas/"));
        Assert.Contains("patch.json", zip.Entries.Select(e => e.FullName));
    }

    [Fact]
    public async Task Packager_RejectsSourceFileOutsideRoot()
    {
        using var ws = new TestWorkspace();
        // Craft a manifest entry that escapes the source root.
        var manifest = new Manifest
        {
            Files =
            [
                new FileEntry { Path = "../escape.bin", Size = 1, Sha256 = HashUtil.Sha256Hex("x") }
            ]
        };
        manifest.Recalculate();
        var diff = ManifestComparer.Compare(null, manifest);
        var packager = new PatchPackager(ws.Root);

        await Assert.ThrowsAsync<PathTraversalException>(() =>
            packager.BuildAsync(diff, manifest, ws.Path_("out"), new PackOptions { ToVersion = "1.0.0" }, null, CancellationToken.None));
    }
}
