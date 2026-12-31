using System.Diagnostics;
using System.Globalization;
using System.Text;
using GitEngineSharp.Files;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Files;

public class WildcardPatternTests
{
    [Fact]
    public void Random_patterns_match_like_Git()
    {
        string[] parts =
        [
            "a", "b", "B", "/", "/", "*", "**", "**/", "/**", "***", "?", "[ab]", "[!a]", "[^b/]", "[a-c]", "[]a]", "[[:upper:]]", "[[:alpha:]-]", "[[:x:]]",
            "[a", "[[:a]", "[a-]", "[c-a]", "[!]]", "-", "]", "[a-b-c]", "[[]", "[[:space:]b]", "[[:]", "[-a]",
        ];
        string[] texts = ["a", "b", "ab", "a/b", "a/b/a", "/a", "a/", "aB", "B/a/ab", "", "[a", "-", "]", "//", "a//b", "a/b/c/b"];
        var random = new Random(7);
        using var git = new TestRepository();
        var file = Path.Join(git.Path, ".git", "config");
        var original = File.ReadAllText(file);
        var patterns = Enumerable.Range(0, 1500)
            .Select(_ => string.Concat(Enumerable.Range(0, random.Next(1, 6)).Select(_ => parts[random.Next(parts.Length)])))
            .Distinct().ToList();

        // Each condition that is met adds the index of its pattern.
        var configuration = new StringBuilder(original);
        for (var i = 0; i < patterns.Count; i++)
        {
            File.WriteAllText(Path.Join(git.Path, ".git", $"p{i}"), $"[met]\n i = {i}\n");
            configuration.Append(CultureInfo.InvariantCulture, $"[includeIf \"hasconfig:remote.*.url:{patterns[i]}\"]\n path = p{i}\n");
        }

        foreach (var text in texts)
        {
            File.WriteAllText(file, $"{configuration}[remote \"o\"]\n url = \"{text}\"\n");
            var expected = git.TryRun("config", "--get-all", "met.i").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
            for (var i = 0; i < patterns.Count; i++)
            {
                var actual = new WildcardPattern(Encoding.UTF8.GetBytes(patterns[i]), isPath: true).IsMatch(Encoding.UTF8.GetBytes(text));
                Assert.True(expected.Contains(i) == actual, $"'{patterns[i]}' and '{text}': Git says {!actual}.");
            }
        }
    }

    [Theory]
    [InlineData("a[[:space:]]", "a\n", true, true)]
    [InlineData("a[[:space:]]", "a\v", false, false)]
    [InlineData("a*b", "a/b", false, true)]
    [InlineData("a?b", "a/b", false, true)]
    [InlineData("A[B-C]", "ab", true, true)]
    [InlineData("[[:upper:]]", "a", true, true)]
    [InlineData("\\*", "*", true, true)]
    [InlineData("\\*", "a", true, false)]
    [InlineData("a\\", "a\\", true, false)]
    [InlineData("a/**\\/b", "a/c/d/b", true, true)]
    [InlineData("a/**\\/b", "a/b", true, false)]
    [InlineData("a**\\/b", "a/c/b", true, false)]
    public void Options_and_escapes(string pattern, string text, bool isPath, bool expected) =>
        Assert.Equal(expected, new WildcardPattern(Encoding.UTF8.GetBytes(pattern), isPath, ignoreCase: true).IsMatch(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Hostile_pattern_takes_a_bounded_time()
    {
        var pattern = new WildcardPattern(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("a*", 1000)) + "b"), isPath: true);
        var time = Stopwatch.StartNew();
        Assert.False(pattern.IsMatch(Encoding.UTF8.GetBytes(new string('a', 4000))));
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }
}
