using GitEngineSharp.Configuration;
using GitEngineSharp.References;

namespace GitEngineSharp.Core.Tests.Configuration;

public class RefspecTests
{
    [Theory]
    [InlineData("+refs/heads/*:refs/remotes/origin/*", "refs/heads/a/b", "refs/remotes/origin/a/b", true)]
    [InlineData("refs/heads/a*b:refs/r/c*d", "refs/heads/aXYb", "refs/r/cXYd", false)]
    [InlineData("refs/heads/a*b:refs/r/c*d", "refs/heads/a", null, false)]
    [InlineData("refs/heads/a*a:refs/r/*", "refs/heads/a", null, false)]
    [InlineData("refs/heads/*:refs/r/*", "refs/tags/a", null, false)]
    [InlineData("refs/heads/main:foo", "refs/heads/main", "refs/heads/foo", false)]
    [InlineData("refs/heads/main:tags/foo", "refs/heads/main", "refs/tags/foo", false)]
    [InlineData("+refs/heads/main:remotes/x/foo", "refs/heads/main", "refs/remotes/x/foo", true)]
    [InlineData("refs/heads/main:refs/foo", "refs/heads/other", null, false)]
    [InlineData("refs/heads/main:", "refs/heads/main", null, false)]
    [InlineData("refs/heads/main", "refs/heads/main", null, false)]
    [InlineData(":refs/heads/a", "HEAD", "refs/heads/a", false)]
    [InlineData("+@:refs/heads/a", "HEAD", "refs/heads/a", true)]
    [InlineData("", "HEAD", null, false)]
    public void Names_are_converted(string rule, string name, string? expected, bool isForced)
    {
        var refspec = Refspec.Parse(rule);
        Assert.Equal((expected, isForced, false), (refspec.GetDestination(name)?.ToString(), refspec.IsForced, refspec.IsNegative));
        if (expected is not null)
        {
            Assert.True(refspec.Matches(name));
            Assert.Equal(name, refspec.GetSource(expected).ToString());
        }
    }

    [Theory]
    [InlineData("^refs/heads/a*b", "refs/heads/aXb", true)]
    [InlineData("^refs/heads/a*b", "refs/heads/b", false)]
    [InlineData("^refs/heads/a", "refs/heads/a", true)]
    [InlineData("^a", "refs/heads/a", false)]
    public void Names_are_excluded(string rule, string name, bool isExcluded)
    {
        var refspec = Refspec.Parse(rule);
        Assert.True(refspec is { IsNegative: true, Destination: null });
        Assert.Equal(isExcluded, refspec.Matches(name));
    }

    [Theory]
    [InlineData("refs/heads/*:refs/x/y")]
    [InlineData("refs/heads/x:refs/x/*")]
    [InlineData("refs/heads/*")]
    [InlineData("a..b")]
    [InlineData("^a:b")]
    [InlineData("^")]
    [InlineData("*/*")]
    [InlineData("*/*:*/*")]
    [InlineData("a:b:c")]
    [InlineData("a b")]
    [InlineData("a:refs/../x")]
    [InlineData("a:refs/x.lock")]
    [InlineData("a:/etc")]
    public void Invalid_rules_are_refused(string rule) => Assert.Throws<GitInvalidDataException>(() => Refspec.Parse(rule));

    [Fact]
    public void Object_IDs_are_not_supported() => Assert.Equal(
        GitFeature.TransferSetting,
        Assert.Throws<GitFeatureNotSupportedException>(() => Refspec.Parse(new string('a', 40) + ":refs/heads/a")).Feature);

    [Fact]
    public void Random_rules_never_give_an_unsafe_name()
    {
        var random = new Random(37);
        string[] parts = ["+", "^", ":", "*", "/", "refs/", "heads/", "a", ".", "..", "@", "{", " ", "\\", "\0", ".lock", "HEAD", "\u00E9", "-"];
        var count = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(10)).Select(_ => parts[random.Next(parts.Length)]));
            Refspec refspec;
            try
            {
                refspec = Refspec.Parse(text);
            }
            catch (GitInvalidDataException)
            {
                continue;
            }

            GitPath source = refspec.Source.ToString().Replace("*", "x/y", StringComparison.Ordinal);
            Assert.True(refspec.Matches(source));
            if (refspec.GetDestination(source) is { } destination)
            {
                count++;
                Assert.StartsWith("refs/", destination.ToString(), StringComparison.Ordinal);
                Assert.True(ReferenceNameRules.IsValid(destination.Bytes), text);
            }
        }

        Assert.NotEqual(0, count);
    }
}
