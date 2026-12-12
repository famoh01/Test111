using System.Text;
using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class HashUtilTests
{
    [Fact]
    public void Sha256Hex_MatchesKnownVector()
    {
        // SHA-256("abc")
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", HashUtil.Sha256Hex("abc"));
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", HashUtil.Sha256Hex(string.Empty));
    }

    [Fact]
    public void Sha256File_MatchesInMemoryHash_ForLargeFile()
    {
        using var ws = new TestWorkspace();
        var data = new byte[3 * 1024 * 1024 + 123];
        new Random(42).NextBytes(data);
        var path = ws.WriteBytes("big.bin", data);

        var fileHash = HashUtil.Sha256File(path);
        var memoryHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data));

        Assert.Equal(memoryHash, fileHash);
    }

    [Fact]
    public async Task Sha256Stream_WorksForAsyncPaths()
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes("last chaos 2018"));
        var hash = await HashUtil.Sha256StreamAsync(ms, CancellationToken.None);
        Assert.Equal(HashUtil.Sha256Hex("last chaos 2018"), hash);
    }

    [Theory]
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", true)]
    [InlineData("abc", "abc", true)]
    [InlineData("abc", "abd", false)]
    [InlineData("abc", null, false)]
    [InlineData(null, "abc", false)]
    public void HashEquals_IsCaseInsensitiveAndNullSafe(string? a, string? b, bool expected)
        => Assert.Equal(expected, HashUtil.HashEquals(a, b));

    [Theory]
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", true)]
    [InlineData("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", true)]
    [InlineData("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015a", false)]
    [InlineData("zzzz16bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsHexSha256_ValidatesShape(string? value, bool expected)
        => Assert.Equal(expected, HashUtil.IsHexSha256(value));
}
