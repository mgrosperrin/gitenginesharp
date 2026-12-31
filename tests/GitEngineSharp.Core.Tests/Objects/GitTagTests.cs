using System.Text;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Objects;

public class GitTagTests
{
    private const string Target = "0123456789abcdef0123456789abcdef01234567";

    private static readonly GitIdentity Tagger = new("Committer", "committer@example.com", DateTimeOffset.FromUnixTimeSeconds(1700000000).ToOffset(TimeSpan.FromHours(1)));

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public void Tags_are_identical_to_those_of_Git(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        File.WriteAllText(Path.Combine(repository.Path, "file"), "content");
        repository.Git("add", ".");
        repository.Git("commit", "-q", "-m", "m");
        repository.Git("tag", "-a", "-m", "First", "base", "HEAD");
        foreach (var (name, revision, type, message) in new[]
        {
            ("v1.0.0", "HEAD", GitObjectType.Commit, "Version 1\n\n\u00c9t\u00e9"),
            ("folder/\u00e9", "HEAD^{tree}", GitObjectType.Tree, "a tree\n"),
            ("blob", "HEAD:file", GitObjectType.Blob, "a file"),
            ("nested", "base", GitObjectType.Tag, "a tag"),
        })
        {
            repository.Git("tag", "-a", "-m", message, name, revision);
            var expected = repository.Run([], "cat-file", "tag", name);

            var tag = GitTag.Create(name, ObjectId.Parse(repository.Git("rev-parse", revision)), Tagger, message, type);

            Assert.Equal(expected, tag.Content.ToArray());
            Assert.Equal(repository.Git("rev-parse", name), tag.Id.ToString());
            Assert.Equal(tag.Id.ToString(), repository.GitWithInput(tag.Content.Span, "mktag", "--strict"));
            AssertSame(tag, GitTag.Parse(expected, algorithm));
        }

        Assert.Empty(repository.GetFsckErrors());
    }

    [Fact]
    public void Unusual_tags_are_read()
    {
        // Without a tagger, as in the first years of Git.
        var tag = GitTag.Parse(Encoding.UTF8.GetBytes($"object {Target}\ntype commit\ntag v0\n\nm\n"));
        Assert.Equal((null, "v0", "m\n"), (tag.Tagger, tag.Name, tag.Message));

        // Signed, with a header added to it and another encoding.
        var text = $"object {Target}\ntype commit\ntag v\u00e9\ntagger \u00c9 <a@x> 1 +0000\nencoding iso-8859-1\nother 1\n 2\n\nm\n-----BEGIN PGP SIGNATURE-----\n";
        tag = GitTag.Parse(Encoding.Latin1.GetBytes(text));
        Assert.Equal(("v\u00e9", "\u00c9", "m\n-----BEGIN PGP SIGNATURE-----\n"), (tag.Name, tag.Tagger!.Name, tag.Message));
        Assert.Equal([new("encoding", "iso-8859-1"), new("other", "1\n2")], tag.AdditionalHeaders);

        // Without a message.
        Assert.Equal("", GitTag.Parse(Encoding.UTF8.GetBytes($"object {Target}\ntype tree\ntag v0\n")).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("object ")]
    [InlineData("object 0123\ntype commit\ntag v\n\n")]
    [InlineData("object 0123456789abcdef0123456789abcdef01234567")]
    [InlineData("object 0123456789abcdef0123456789abcdef01234567\ntype other\ntag v\n\n")]
    [InlineData("object 0123456789abcdef0123456789abcdef01234567\ntag v\ntype commit\n\n")]
    [InlineData("object 0123456789abcdef0123456789abcdef01234567\ntype commit\n\ntag v\n")]
    [InlineData("type commit\nobject 0123456789abcdef0123456789abcdef01234567\ntag v\n\n")]
    public void Malformed_tags_are_refused(string content) =>
        Assert.Throws<GitInvalidDataException>(() => GitTag.Parse(Encoding.UTF8.GetBytes(content)));

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("a..b")]
    [InlineData("a\nb")]
    [InlineData("-d")]
    [InlineData("HEAD")]
    [InlineData("refs/tags/v1")]
    [InlineData("v.lock")]
    public void Invalid_names_are_refused(string name) =>
        Assert.Throws<ArgumentException>(() => GitTag.Create(name, ObjectId.Parse(Target), Tagger, "m"));

    [Fact]
    public void Other_invalid_arguments_are_refused()
    {
        var target = ObjectId.Parse(Target);
        Assert.Throws<ArgumentException>(() => GitTag.Create("v", ObjectId.Null(GitHashAlgorithm.Sha1), Tagger, "m"));
        Assert.Throws<ArgumentException>(() => GitTag.Create("v", target, Tagger, "a\0b"));
        Assert.Throws<ArgumentException>(() => GitTag.Create("v", target, Tagger, "m", GitObjectType.None));
        Assert.ThrowsAny<ArgumentException>(() => GitTag.Create("v", target, Tagger, "\ud800"));
    }

    private static void AssertSame(GitTag expected, GitTag actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal((expected.TargetId, expected.TargetType), (actual.TargetId, actual.TargetType));
        Assert.Equal((expected.Name, expected.Tagger, expected.Message), (actual.Name, actual.Tagger, actual.Message));
        Assert.Empty(actual.AdditionalHeaders);
    }
}
