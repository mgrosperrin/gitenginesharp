using System.Text;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Objects;

public class GitCommitTests
{
    private const string Tree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";
    private static readonly GitIdentity Identity = new("A", "a@x", DateTimeOffset.UnixEpoch);

    [Fact]
    public void Unknown_headers_are_preserved()
    {
        var content = Encoding.UTF8.GetBytes(
            $"tree {Tree}\nauthor A <a@x> 1 +0000\ncommitter C <c@x> 2 -0130\ngpgsig -----BEGIN\n \n line\n -----END\nflag\nother v\n\nMessage\n\nBody\n");

        var commit = GitCommit.Parse(content);

        Assert.Equal(content, commit.Content.ToArray());
        Assert.Equal(
            [new("gpgsig", "-----BEGIN\n\nline\n-----END"), new("flag", ""), new("other", "v")],
            commit.AdditionalHeaders);
        Assert.Equal("Message\n\nBody\n", commit.Message);
        Assert.Equal(-90, commit.Committer.OffsetMinutes);
    }

    // The expected values were observed with "git log --format=%an|%ae|%at --date=raw".
    [Theory]
    [InlineData("A <a@x> 1700000000 +0130", "A", "a@x", 1700000000, 90)]
    [InlineData("A <a@x>", "A", "a@x", 0, 0)]
    [InlineData("A", "", "", 0, 0)]
    [InlineData("A <a@x 1700000000 +0000", "", "", 0, 0)]
    [InlineData("A <a<b>@x> 1700000000 +0000", "A", "a<b", 1700000000, 0)]
    [InlineData("A <a@x> -5 +0000", "A", "a@x", 0, 0)]
    [InlineData("A <a@x> 1700000000", "A", "a@x", 0, 0)]
    [InlineData("A <a@x> 1700000000 0130", "A", "a@x", 0, 0)]
    [InlineData(" A  < a@x > 1700000000 -0130", " A", " a@x ", 1700000000, -90)]
    [InlineData("<a@x> 1700000000 +0000", "", "a@x", 1700000000, 0)]
    [InlineData("A <a@x> 99999999999999999999 +0000", "A", "a@x", 0, 0)]
    [InlineData("A <a@x> 1700000000 +9999", "A", "a@x", 1700000000, 6039)]
    [InlineData("A <a@x> 9223372036854775807 -1400", "A", "a@x", long.MaxValue, -840)]
    public void Malformed_identities_are_read_as_git_does(string line, string name, string email, long seconds, int offset)
    {
        var commit = GitCommit.Parse(Encoding.UTF8.GetBytes($"tree {Tree}\nauthor {line}\n\nm"));

        Assert.Equal(name, commit.Author.Name);
        Assert.Equal(email, commit.Author.Email);
        Assert.Equal(seconds, commit.Author.UnixTimeSeconds);
        Assert.Equal(offset, commit.Author.OffsetMinutes);
        _ = commit.Author.When;
    }

    [Theory]
    [InlineData("")]
    [InlineData("tree ")]
    [InlineData("tree 4b825dc642cb6eb9a060e54bf8d69288fbee4904")]
    [InlineData("tree 4b825dc642cb6eb9a060e54bf8d69288fbee490\n\n")]
    [InlineData("author A <a@x> 1 +0000\n\n")]
    [InlineData("tree 4b825dc642cb6eb9a060e54bf8d69288fbee4904\nparent 12\n\n")]
    public void Content_without_valid_ids_is_refused(string content) =>
        Assert.Throws<GitInvalidDataException>(() => GitCommit.Parse(Encoding.UTF8.GetBytes(content)));

    [Fact]
    public void Truncated_content_never_causes_another_error()
    {
        var content = Encoding.UTF8.GetBytes(
            $"tree {Tree}\nparent {Tree}\nauthor A <a@x> 1 +0000\ncommitter C <c@x> 2 -0130\nencoding UTF-8\ngpgsig a\n b\n\nm");
        for (var length = 0; length < content.Length; length++)
        {
            try
            {
                Assert.Equal(length, GitCommit.Parse(content.AsMemory(0, length)).Content.Length);
            }
            catch (GitInvalidDataException)
            {
                // The only accepted error.
            }
        }
    }

    [Fact]
    public void Declared_encoding_is_used()
    {
        using var repository = new TestRepository();
        repository.GitWithInput([], "mktree");
        var id = repository.GitWithInput([0xE9, (byte)'\n'], "-c", "i18n.commitEncoding=ISO-8859-1", "commit-tree", Tree);

        var commit = GitCommit.Parse(repository.Run([], "cat-file", "commit", id));

        Assert.Equal(id, commit.Id.ToString());
        Assert.Equal("\u00e9\n", commit.Message);
        Assert.Equal(new GitObjectHeader("encoding", "ISO-8859-1"), Assert.Single(commit.AdditionalHeaders));
    }

    [Theory]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public void Characters_that_would_forge_headers_are_refused(string text)
    {
        Assert.Throws<ArgumentException>(() => new GitIdentity(text, "a@x", DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentException>(() => new GitIdentity("A", text, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void Values_that_git_cannot_store_are_refused()
    {
        var tree = ObjectId.Parse(Tree);

        Assert.Throws<ArgumentException>(() => new GitIdentity(" \" ", "a@x", DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GitIdentity("A", "a@x", DateTimeOffset.UnixEpoch.AddSeconds(-1)));
        Assert.Throws<ArgumentException>(() => GitCommit.Create(default, [], Identity, Identity, "m"));
        Assert.Throws<ArgumentException>(() => GitCommit.Create(tree, [default], Identity, Identity, "m"));
        Assert.Throws<ArgumentException>(() => GitCommit.Create(tree, [tree, tree], Identity, Identity, "m"));
        Assert.Throws<ArgumentException>(() => GitCommit.Create(tree, [ObjectId.Null(GitHashAlgorithm.Sha256)], Identity, Identity, "m"));
        Assert.Throws<ArgumentException>(() => GitCommit.Create(tree, [], Identity, Identity, "a\0b"));
        Assert.ThrowsAny<ArgumentException>(() => GitCommit.Create(tree, [], Identity, Identity, "\ud800"));
    }
}
