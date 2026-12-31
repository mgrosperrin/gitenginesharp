using System.Text;
using GitEngineSharp.Files;

namespace GitEngineSharp.Core.Tests.Files;

/// <summary>The comparison with Git is made by the tests of the files that contain patterns.</summary>
public class PathPatternTests
{
    [Theory]
    [InlineData("a", "a", true)]
    [InlineData("a", "b/a", true)]
    [InlineData("a", "a/b", false)]
    [InlineData("/a", "b/a", false)]
    [InlineData("/a", "a", true)]
    [InlineData("a/b", "a/b", true)]
    [InlineData("a/b", "c/a/b", false)]
    [InlineData("*.x", "a/b.x", true)]
    [InlineData("a*.x", "a.x", true)]
    [InlineData("a.*.x", "a.x", false)]
    [InlineData("a*", "b/a", true)]
    [InlineData("/*.x", "a/b.x", false)]
    [InlineData("a/*", "a/b/c", false)]
    [InlineData("a/**", "a/b/c", true)]
    [InlineData("a/**/c", "a/c", true)]
    [InlineData("a**/c", "ab/d/c", false)]
    [InlineData("*b\\", "ab\\", false)]
    [InlineData("A*.X", "a.x", false)]
    [InlineData("A*.X", "ab.x", true, true)]
    [InlineData("É", "é", false, true)]
    [InlineData("", "a", false)]
    public void Path_is_compared(string pattern, string path, bool isMatch, bool ignoreCase = false) =>
        Assert.Equal(isMatch, new PathPattern(Encoding.UTF8.GetBytes(pattern), ignoreCase).IsMatch(Encoding.UTF8.GetBytes(path), isDirectory: false));

    [Fact]
    public void Slash_at_the_end_excludes_files()
    {
        var pattern = new PathPattern("a/"u8.ToArray(), ignoreCase: false);
        Assert.True(pattern.IsMatch("b/a"u8, isDirectory: true));
        Assert.False(pattern.IsMatch("b/a"u8, isDirectory: false));
    }
}
