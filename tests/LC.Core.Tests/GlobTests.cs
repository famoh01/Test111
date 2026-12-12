using LC.Core.Util;
using Xunit;

namespace LC.Core.Tests;

public class GlobTests
{
    [Theory]
    [InlineData("*.log", "client.log", true)]
    [InlineData("*.log", "sub/client.log", false)] // single star does not cross directories
    [InlineData("**/*.log", "sub/deep/client.log", true)]
    [InlineData("**/*.log", "client.log", true)]
    [InlineData("data/*.txt", "data/a.txt", true)]
    [InlineData("data/*.txt", "data/sub/a.txt", false)]
    [InlineData("data/**", "data/sub/a.txt", true)]
    [InlineData("**/Screenshots/**", "x/Screenshots/a.jpg", true)]
    [InlineData("file?.2", "file1.2", true)]
    [InlineData("file[0-9].txt", "file7.txt", true)]
    [InlineData("file[0-9].txt", "filex.txt", false)]
    [InlineData("file[!0-9].txt", "filex.txt", true)]
    [InlineData("file?.txt", "file1.txt", true)]
    [InlineData("file?.txt", "file12.txt", false)]
    [InlineData("SETTINGS.INI", "settings.ini", true)]
    public void Matches(string pattern, string path, bool expected)
        => Assert.Equal(expected, new Glob(pattern).IsMatch(path));

    [Fact]
    public void MatchesPathOrAncestor_MatchesParentDirectories()
    {
        var set = new GlobSet(["Screenshots", "logs/**"]);
        Assert.True(GlobSet.MatchesPathOrAncestor(set, "Screenshots/2024/a.jpg"));
        Assert.True(GlobSet.MatchesPathOrAncestor(set, "logs/x.txt"));
        Assert.False(GlobSet.MatchesPathOrAncestor(set, "data/x.txt"));
    }

    [Fact]
    public void EmptySet_MatchesNothing()
    {
        Assert.False(GlobSet.Empty.IsMatch("anything.txt"));
    }

    [Fact]
    public void InvalidPattern_IsHandledGracefully()
    {
        // Unterminated class must not throw at construction.
        var glob = new Glob("a[bc");
        Assert.NotNull(glob);
    }
}
