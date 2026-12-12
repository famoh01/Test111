using LC.Core.Models;
using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class ManifestTests
{
    private static FileEntry E(string path, string content) => new()
    {
        Path = path,
        Size = content.Length,
        Sha256 = HashUtil.Sha256Hex(content),
        ModifiedUtc = DateTimeOffset.UnixEpoch
    };

    private static Manifest Build(params FileEntry[] entries)
    {
        var manifest = new Manifest { GameVersion = "1.0.0", Files = entries.ToList() };
        manifest.Recalculate();
        return manifest;
    }

    [Fact]
    public void Recalculate_SortsFilesAndSumsSizes()
    {
        var manifest = Build(E("b.txt", "22"), E("a.txt", "1"), E("C/x.txt", "333"));
        Assert.Equal(["a.txt", "b.txt", "C/x.txt"], manifest.Files.Select(f => f.Path));
        Assert.Equal(6, manifest.TotalSize);
        Assert.Equal(3, manifest.FileCount);
        Assert.True(HashUtil.IsHexSha256(manifest.RootHash));
    }

    [Fact]
    public void RootHash_IsStableAcrossOrderingAndVersion()
    {
        var m1 = Build(E("a.txt", "1"), E("b.txt", "2"));
        var m2 = Build(E("b.txt", "2"), E("a.txt", "1"));
        m2.GameVersion = "9.9.9";
        m2.Recalculate();
        Assert.Equal(m1.RootHash, m2.RootHash);
    }

    [Fact]
    public void RootHash_ChangesWhenAnyFileChanges()
    {
        var a = Build(E("a.txt", "1"), E("b.txt", "2"));
        var b = Build(E("a.txt", "1"), E("b.txt", "3"));
        Assert.NotEqual(a.RootHash, b.RootHash);
    }

    [Fact]
    public void Compare_DetectsAddedModifiedDeleted()
    {
        var oldManifest = Build(E("keep.txt", "same"), E("mod.txt", "old"), E("gone.txt", "bye"));
        var newManifest = Build(E("keep.txt", "same"), E("mod.txt", "new-value"), E("added.txt", "new"));

        var diff = ManifestComparer.Compare(oldManifest, newManifest);

        Assert.Single(diff.Added);
        Assert.Equal("added.txt", diff.Added.Single().Path);
        Assert.Single(diff.Modified);
        Assert.Equal("mod.txt", diff.Modified.Single().Path);
        Assert.Single(diff.Deleted);
        Assert.Equal("gone.txt", diff.Deleted.Single().Path);
        Assert.Equal(3, diff.TotalCount);
    }

    [Fact]
    public void Compare_SizeChangeAloneCountsAsModified()
    {
        var oldEntry = new FileEntry { Path = "x.bin", Size = 10, Sha256 = HashUtil.Sha256Hex("x") };
        var newEntry = new FileEntry { Path = "x.bin", Size = 11, Sha256 = HashUtil.Sha256Hex("x") };
        var diff = ManifestComparer.Compare(Build(oldEntry), Build(newEntry));
        Assert.Single(diff.Modified);
    }

    [Fact]
    public void Compare_FirstInstall_EverythingIsAdded()
    {
        var target = Build(E("a.bin", "a"), E("b/c.bin", "c"));
        var diff = ManifestComparer.Compare(null, target);
        Assert.Equal(2, diff.AddedCount);
        Assert.Equal(0, diff.DeletedCount);
        Assert.Equal(2, diff.BytesToDownload);
    }

    [Fact]
    public void Compare_IsCaseInsensitiveOnPaths()
    {
        var oldManifest = Build(E("Data/File.txt", "content"));
        var newManifest = Build(E("data/file.txt", "content"));
        var diff = ManifestComparer.Compare(oldManifest, newManifest);
        // Same content, different casing: treated as one modified+one added deletion pair only if hashes differ;
        // here the content matches and the dictionary is case-insensitive so nothing is reported deleted.
        Assert.Equal(0, diff.DeletedCount);
    }

    [Fact]
    public void Compare_EmptyDiff_ReportsEmpty()
    {
        var m = Build(E("a", "1"));
        var diff = ManifestComparer.Compare(m, Build(E("a", "1")));
        Assert.True(diff.IsEmpty);
        Assert.Equal(0, diff.BytesToDownload);
    }
}
