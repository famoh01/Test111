using LC.Core.Delta;
using Xunit;
using Xunit.Abstractions;

namespace LC.Core.Tests;

/// <summary>Temporary diagnostic used while bringing the delta codec up; prints real byte layout.</summary>
public class DeltaDebugProbe
{
    private readonly ITestOutputHelper _out;
    public DeltaDebugProbe(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Probe_HeaderAndFirstOpcode()
    {
        using var ws = new TestWorkspace();
        var src = ws.WriteBytes("s.bin", new byte[8192]);
        var data = new byte[10000];
        new Random(1).NextBytes(data);
        var tgt = ws.WriteBytes("t.bin", data);
        var delta = BinaryDelta.Create(src, tgt);
        var bytes = delta.Data;
        _out.WriteLine($"delta length = {bytes.Length}");
        _out.WriteLine($"magic = 0x{System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes):X8} (expect 0x3144434C)");
        _out.WriteLine($"declared target = {System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4))} (expect 10000)");
        _out.WriteLine($"block size = {System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8))} (expect 4096)");
        _out.WriteLine($"first opcode = {bytes[12]} (0=copy,1=literal)");
        _out.WriteLine($"hex[0..40] = {Convert.ToHexString(bytes.AsSpan(0, Math.Min(40, bytes.Length)))}");
        Assert.Equal((uint)10000, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.True(bytes.Length > 10000, "delta must contain the literal payload");
    }
}
