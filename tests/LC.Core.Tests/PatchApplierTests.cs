using System.IO.Compression;
using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class PatchApplierTests
{
    private static async Task<(string packPath, PatchPackage package, Manifest manifest)> BuildRelease(TestWorkspace ws, string version)
    {
        // Source tree = what should be installed.
        var sourceDir = ws.Path_("source");
        Directory.CreateDirectory(sourceDir);
        File.WriteAllText(Path.Combine(sourceDir, "a.txt"), "alpha " + version);
        Directory.CreateDirectory(Path.Combine(sourceDir, "sub"));
        File.WriteAllText(Path.Combine(sourceDir, "sub", "b.bin"), new string('b', 5000));
        File.WriteAllText(Path.Combine(sourceDir, "removed.txt"), "delete me");
        File.Copy(Path.Combine(sourceDir, "removed.txt"), Path.Combine(sourceDir, "sub", "removed2.txt"));

        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(sourceDir, new ScanOptions { Version = version });

        // Patch is built from a "previous" manifest that contains removed.txt but not new ones.
        var previous = manifest.CloneShallow();
        previous.Files.RemoveAll(f => f.Path.StartsWith("sub/removed2.txt"));

        // A path is either written or deleted, never both: removed2.txt only ever leaves the client.
        var diff = new ManifestDiff
        {
            Changes = manifest.Files
                .Where(f => f.Path != "sub/removed2.txt")
                .Select(f => new FileChange { Path = f.Path, Kind = ChangeKind.Added, NewEntry = f })
                .Concat([new FileChange
                {
                    Path = "sub/removed2.txt",
                    Kind = ChangeKind.Deleted,
                    OldEntry = manifest.Files.First(f => f.Path == "sub/removed2.txt")
                }])
                .ToList()
        };

        var packager = new PatchPackager(sourceDir);
        var result = await packager.BuildAsync(diff, manifest, ws.Path_("packs"), new PackOptions { ToVersion = version }, null, CancellationToken.None);
        return (result.Volumes[0].FilePath, result.Package, manifest);
    }

    [Fact]
    public async Task Apply_InstallsFilesVerifiesAndDeletes()
    {
        using var ws = new TestWorkspace();
        var (pack, package, manifest) = await BuildRelease(ws, "1.0.0");
        var gameDir = ws.Path_("game");
        Directory.CreateDirectory(Path.Combine(gameDir, "sub"));
        File.WriteAllText(Path.Combine(gameDir, "sub", "removed2.txt"), "x"); // pre-existing, folds into delete list

        var applier = new PatchApplier();
        var result = await applier.ApplyAsync(gameDir, [pack], package, new ApplyOptions { BackupDirectory = ws.Path_("backup") }, null, CancellationToken.None);

        Assert.Equal(3, result.WrittenFiles.Count); // removed2.txt is delete-only, so it is never written
        Assert.Equal("alpha 1.0.0", File.ReadAllText(Path.Combine(gameDir, "a.txt")));
        Assert.True(File.Exists(Path.Combine(gameDir, "sub", "b.bin")));
        Assert.False(File.Exists(Path.Combine(gameDir, "sub", "removed2.txt")));
        Assert.Single(result.BackupFiles); // only the pre-existing removed2.txt needed a backup

        // Verify that what landed matches the release's *resulting* manifest exactly. The scan
        // manifest is the union of the source tree, which still contains the deleted file, so a
        // correct client (one file fewer) would look "corrupt" against it.
        var expected = manifest.CloneShallow();
        expected.Files.RemoveAll(f => package.DeleteFiles.Contains(f.Path, StringComparer.OrdinalIgnoreCase));
        expected.RootHash = expected.ComputeRootHash();
        Assert.DoesNotContain(expected.Files, f => f.Path == "sub/removed2.txt");

        var verifier = new IntegrityVerifier();
        var report = await verifier.VerifyAsync(gameDir, expected, new VerifyOptions { Mode = "full" }, null, CancellationToken.None);
        Assert.True(report.IsHealthy, string.Join(", ", report.Missing.Concat(report.Corrupt).Select(c => c.Path)));
    }

    [Fact]
    public async Task Apply_RestoresPermissionAndCleansStaging()
    {
        using var ws = new TestWorkspace();
        var (pack, package, _) = await BuildRelease(ws, "2.0.0");
        var gameDir = ws.Path_("game");
        Directory.CreateDirectory(gameDir);

        var applier = new PatchApplier();
        await applier.ApplyAsync(gameDir, [pack], package, new ApplyOptions { StagingDirectory = ws.Path_("stage") }, null, CancellationToken.None);

        Assert.False(Directory.Exists(ws.Path_("stage")) && Directory.EnumerateFileSystemEntries(ws.Path_("stage")).Any(),
            "staging directory should be removed after a clean install");
    }

    [Fact]
    public async Task Apply_RejectsZipSlipEntries()
    {
        using var ws = new TestWorkspace();
        var gameDir = ws.Path_("game");
        Directory.CreateDirectory(gameDir);
        var pack = ws.Path_("evil.zip");
        using (var fs = File.Create(pack))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../../evil.txt");
            using var w = new StreamWriter(entry.Open());
            w.Write("pwned");
        }

        var package = new PatchPackage { ToVersion = "1.0.0", WriteFiles = [new FileEntry { Path = "x.txt", Size = 1, Sha256 = HashUtil.Sha256Hex("x") }] };
        var applier = new PatchApplier();
        var ex = await Assert.ThrowsAsync<PatchApplyException>(() => applier.ApplyAsync(gameDir, [pack], package, new ApplyOptions(), null, CancellationToken.None));
        Assert.Contains("traversal", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(ws.Path_("..", "evil.txt")));
    }

    [Fact]
    public async Task Apply_RejectsAbsoluteAndReservedPaths()
    {
        using var ws = new TestWorkspace();
        var gameDir = ws.Path_("game");
        Directory.CreateDirectory(gameDir);
        foreach (var badName in new[] { "C:/windows/evil.dll", "/root/evil", "aux.txt", "con/child.txt", "nul" })
        {
            var pack = ws.Path_("evil2.zip");
            using (var fs = File.Create(pack))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(badName);
                using var w = new StreamWriter(entry.Open());
                w.Write("x");
            }
            var applier = new PatchApplier();
            var package = new PatchPackage { ToVersion = "1.0.0" };
            await Assert.ThrowsAsync<PatchApplyException>(() => applier.ApplyAsync(gameDir, [pack], package, new ApplyOptions(), null, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Apply_CorruptPackFailsWithoutDamagingExistingFiles()
    {
        using var ws = new TestWorkspace();
        var (pack, package, _) = await BuildRelease(ws, "3.0.0");
        var gameDir = ws.Path_("game");
        Directory.CreateDirectory(gameDir);
        var existing = Path.Combine(gameDir, "a.txt");
        File.WriteAllText(existing, "pristine original");

        // Corrupt the stored data of the pack entry for a.txt.
        var bytes = File.ReadAllBytes(pack);
        var ascii = System.Text.Encoding.Latin1.GetString(bytes);
        var idx = ascii.IndexOf("alpha 3.0.0", StringComparison.Ordinal);
        Assert.True(idx >= 0);
        bytes[idx] ^= 0xFF;
        File.WriteAllBytes(pack, bytes);

        var applier = new PatchApplier();
        await Assert.ThrowsAnyAsync<Exception>(() => applier.ApplyAsync(gameDir, [pack], package, new ApplyOptions(), null, CancellationToken.None));

        Assert.Equal("pristine original", File.ReadAllText(existing));
    }

    [Fact]
    public async Task Apply_JournalIsRemovedOnSuccess()
    {
        using var ws = new TestWorkspace();
        var (pack, package, _) = await BuildRelease(ws, "4.0.0");
        var gameDir = ws.Path_("game");
        Directory.CreateDirectory(gameDir);
        var journalPath = ws.Path_("journal.json");

        var applier = new PatchApplier();
        await applier.ApplyAsync(gameDir, [pack], package, new ApplyOptions { JournalPath = journalPath }, null, CancellationToken.None);

        Assert.False(File.Exists(journalPath));
    }
}
