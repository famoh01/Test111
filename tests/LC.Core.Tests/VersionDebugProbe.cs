using LC.Core.Util;
using Xunit;
using Xunit.Abstractions;

namespace LC.Core.Tests;

public class VersionDebugProbe
{
    private readonly ITestOutputHelper _out;
    public VersionDebugProbe(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Probe()
    {
        _out.WriteLine($"parse 1.0.0 = {VersionUtil.TryParse("1.0.0", out var a)} -> {a}");
        _out.WriteLine($"parse 1.0.1 = {VersionUtil.TryParse("1.0.1", out var b)} -> {b}");
        _out.WriteLine($"compare(1.0.1, 1.0.0) = {VersionUtil.Compare("1.0.1", "1.0.0")}");
        _out.WriteLine($"compare(1.0.0, 1.0.1) = {VersionUtil.Compare("1.0.0", "1.0.1")}");
        _out.WriteLine($"isNewer(1.0.1, 1.0.0) = {VersionUtil.IsNewer("1.0.1", "1.0.0")}");
        _out.WriteLine($"isNewer(1.0.0, 1.0.1) = {VersionUtil.IsNewer("1.0.0", "1.0.1")}");
        Assert.True(VersionUtil.IsNewer("1.0.1", "1.0.0"));
    }
}
