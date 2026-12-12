using LC.Core.Delta;
using Xunit;

namespace LC.Core.Tests;

public class BinaryDeltaTests
{
    private static byte[] RandomBytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    [Fact]
    public void Delta_ReconstructsModifiedFileExactly()
    {
        using var ws = new TestWorkspace();
        var original = RandomBytes(512 * 1024, 1);
        var modified = (byte[])original.Clone();
        // change a few scattered regions
        for (var i = 1000; i < 4000; i++) modified[i] ^= 0x5A;
        for (var i = 300_000; i < 300_100; i++) modified[i] = 0xFF;

        var sourcePath = ws.WriteBytes("original.bin", original);
        var targetPath = ws.WriteBytes("modified.bin", modified);

        var delta = BinaryDelta.Create(sourcePath, targetPath);
        Assert.True(delta.DeltaLength < modified.Length / 2, "delta should be much smaller than the file");

        var deltaPath = ws.WriteBytes("change.lcdelta", delta.Data);
        var outputPath = ws.Path_("rebuilt.bin");
        var result = BinaryDelta.Apply(sourcePath, deltaPath, outputPath);

        Assert.True(result.HashVerified);
        Assert.Equal(modified, File.ReadAllBytes(outputPath));
        Assert.Equal(result.ExpectedLength, new FileInfo(outputPath).Length);
    }

    [Fact]
    public void Delta_DeclaresCorrectTargetLengthAndRoundTripsEverySize()
    {
        using var ws = new TestWorkspace();
        foreach (var size in new[] { 0, 1, 4095, 4096, 4097, 65536, 65537, 300_001 })
        {
            var a = RandomBytes(Math.Max(1, size / 2), size + 1);
            var b = RandomBytes(size, size + 2);
            var src = ws.WriteBytes($"a{size}.bin", a);
            var tgt = ws.WriteBytes($"b{size}.bin", b);
            var delta = BinaryDelta.Create(src, tgt);
            var header = BinaryDelta.ReadHeader(ws.WriteBytes($"d{size}.lcdelta", delta.Data));
            Assert.Equal((uint)size, header.TargetLength);
            var result = BinaryDelta.Apply(src, ws.Path_($"d{size}.lcdelta"), ws.Path_($"out{size}.bin"));
            Assert.True(result.HashVerified, $"size {size}");
            Assert.Equal(b, File.ReadAllBytes(ws.Path_($"out{size}.bin")));
        }
    }

    [Fact]
    public void Delta_HandlesCompletelyDifferentFiles()
    {
        using var ws = new TestWorkspace();
        var a = RandomBytes(128 * 1024, 7);
        var b = RandomBytes(128 * 1024, 8);
        var src = ws.WriteBytes("a.bin", a);
        var tgt = ws.WriteBytes("b.bin", b);

        var delta = BinaryDelta.Create(src, tgt);
        var deltaPath = ws.WriteBytes("d.lcdelta", delta.Data);
        var outPath = ws.Path_("out.bin");
        var result = BinaryDelta.Apply(src, deltaPath, outPath);

        Assert.True(result.HashVerified);
        Assert.Equal(b, File.ReadAllBytes(outPath));
    }

    [Fact]
    public void Delta_HandlesEmptyAndTinyFiles()
    {
        using var ws = new TestWorkspace();
        var src = ws.WriteBytes("empty.bin", []);
        var tgt = ws.WriteBytes("tiny.bin", [1, 2, 3]);

        var delta = BinaryDelta.Create(src, tgt);
        var deltaPath = ws.WriteBytes("d.lcdelta", delta.Data);
        var outPath = ws.Path_("out.bin");
        var result = BinaryDelta.Apply(src, deltaPath, outPath);
        Assert.True(result.HashVerified);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(outPath));
    }

    [Fact]
    public void Delta_DetectsCorruptSource()
    {
        using var ws = new TestWorkspace();
        var a = RandomBytes(64 * 1024, 3);
        var b = (byte[])a.Clone();
        b[0] ^= 0xFF;
        var src = ws.WriteBytes("a.bin", a);
        var tgt = ws.WriteBytes("b.bin", b);
        var delta = BinaryDelta.Create(src, tgt);

        // Corrupt the source before applying.
        ws.WriteBytes("a.bin", RandomBytes(64 * 1024, 99));

        var deltaPath = ws.WriteBytes("d.lcdelta", delta.Data);
        var outPath = ws.Path_("out.bin");
        var result = BinaryDelta.Apply(src, deltaPath, outPath);
        Assert.False(result.HashVerified);
    }

    [Fact]
    public void Delta_RejectsCorruptDeltaHeader()
    {
        using var ws = new TestWorkspace();
        var src = ws.WriteBytes("a.bin", RandomBytes(1024, 5));
        var bad = ws.WriteBytes("bad.lcdelta", RandomBytes(256, 6));
        Assert.Throws<InvalidDataException>(() => BinaryDelta.Apply(src, bad, ws.Path_("out.bin")));
    }

    [Fact]
    public void Delta_RejectsTruncatedPayload()
    {
        using var ws = new TestWorkspace();
        var a = RandomBytes(64 * 1024, 11);
        var b = RandomBytes(64 * 1024, 12);
        var src = ws.WriteBytes("a.bin", a);
        var tgt = ws.WriteBytes("b.bin", b);
        var delta = BinaryDelta.Create(src, tgt);
        var truncated = ws.WriteBytes("trunc.lcdelta", delta.Data[..(delta.Data.Length / 2)]);
        Assert.Throws<InvalidDataException>(() => BinaryDelta.Apply(src, truncated, ws.Path_("out.bin")));
    }

    [Fact]
    public void Delta_TargetLongerThanSource_Works()
    {
        using var ws = new TestWorkspace();
        var a = RandomBytes(10_000, 21);
        var b = new byte[200_000];
        Random.Shared.NextBytes(b);
        Array.Copy(a, b, a.Length);

        var src = ws.WriteBytes("a.bin", a);
        var tgt = ws.WriteBytes("b.bin", b);
        var delta = BinaryDelta.Create(src, tgt);
        var deltaPath = ws.WriteBytes("d.lcdelta", delta.Data);
        var outPath = ws.Path_("out.bin");
        var result = BinaryDelta.Apply(src, deltaPath, outPath);
        Assert.True(result.HashVerified);
        Assert.Equal(b, File.ReadAllBytes(outPath));
    }

    [Fact]
    public void Delta_RealisticLargeFile_GivesBigSavings()
    {
        using var ws = new TestWorkspace();
        // Simulate a 16 MB texture pack where 10% of blocks change.
        var original = RandomBytes(16 * 1024 * 1024, 33);
        var modified = (byte[])original.Clone();
        var rng = new Random(44);
        for (var i = 0; i < 400; i++)
        {
            var offset = rng.Next(0, modified.Length - 4096);
            rng.NextBytes(modified.AsSpan(offset, 4096));
        }

        var src = ws.WriteBytes("pack.bin", original);
        var tgt = ws.WriteBytes("pack2.bin", modified);
        var delta = BinaryDelta.Create(src, tgt);

        Assert.True(delta.Ratio < 0.2, $"expected <20% delta, got {delta.Ratio:P1}");
    }
}
