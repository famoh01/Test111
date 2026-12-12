using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class PathUtilTests
{
    [Theory]
    [InlineData("..\\evil.txt")]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("C:\\Windows\\system32\\evil.dll")]
    [InlineData("/etc/passwd")]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveInside_RejectsTraversal(string candidate)
    {
        var root = Path.Combine(Path.GetTempPath(), "lc-root");
        Assert.Throws<PathTraversalException>(() => PathUtil.ResolveInside(root, candidate));
    }

    [Theory]
    [InlineData("data/file.txt")]
    [InlineData("a/b/c.bin")]
    [InlineData("weird name [1].txt")]
    public void ResolveInside_AcceptsNormalPaths(string candidate)
    {
        var root = Path.Combine(Path.GetTempPath(), "lc-root");
        var resolved = PathUtil.ResolveInside(root, candidate);
        Assert.StartsWith(Path.GetFullPath(root), resolved);
    }

    [Fact]
    public void ResolveInside_NormalizesBackslashes()
    {
        var root = Path.Combine(Path.GetTempPath(), "lc-root");
        var resolved = PathUtil.ResolveInside(root, "a\\b\\c.txt");
        Assert.EndsWith(Path.Combine("a", "b", "c.txt"), resolved);
    }

    [Fact]
    public void ToRelative_UsesForwardSlashes()
    {
        var root = Path.Combine(Path.GetTempPath(), "lc-root");
        var child = Path.Combine(root, "a", "b", "c.txt");
        Assert.Equal("a/b/c.txt", PathUtil.ToRelative(root, child));
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(512L, "512 B")]
    [InlineData(1024L, "1 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(20L * 1024 * 1024 * 1024, "20 GB")]
    public void FormatBytes_IsReadable(long bytes, string expected)
        => Assert.Equal(expected, PathUtil.FormatBytes(bytes));

    [Fact]
    public void IsInside_DetectsContainment()
    {
        var root = Path.Combine(Path.GetTempPath(), "lc-root");
        Assert.True(PathUtil.IsInside(root, Path.Combine(root, "x", "y.txt")));
        Assert.False(PathUtil.IsInside(root, Path.Combine(Path.GetTempPath(), "other", "y.txt")));
    }
}
