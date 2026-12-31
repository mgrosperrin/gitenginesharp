using System.Text;

namespace GitEngineSharp.Core.Tests.Objects;

public class GitTreeTests
{
    private static readonly ObjectId Id = ObjectId.Parse("0123456789abcdef0123456789abcdef01234567");

    [Theory]
    [InlineData("100664", GitFileMode.File)]
    [InlineData("100600", GitFileMode.File)]
    [InlineData("100777", GitFileMode.Executable)]
    [InlineData("040000", GitFileMode.Directory)]
    [InlineData("40755", GitFileMode.Directory)]
    [InlineData("120777", GitFileMode.SymbolicLink)]
    [InlineData("0", GitFileMode.Submodule)]
    public void Unusual_modes_are_read_as_git_does_and_preserved(string mode, GitFileMode expected)
    {
        var content = Entry(mode, "f", 20);

        var tree = GitTree.Parse(content);

        Assert.Equal(expected, Assert.Single(tree.Entries).Mode);
        Assert.Equal(content, tree.Content.ToArray());
    }

    [Theory]
    [InlineData("", "f", 20)]
    [InlineData("100648", "f", 20)]
    [InlineData("99999999999999999999", "f", 20)]
    [InlineData("77777777777777777777", "f", 20)]
    [InlineData("100644", "", 20)]
    [InlineData("100644", "f", 19)]
    [InlineData("100644", "f", 0)]
    public void Malformed_entries_are_refused(string mode, string name, int idLength) =>
        Assert.Throws<GitInvalidDataException>(() => GitTree.Parse(Entry(mode, name, idLength)));

    [Fact]
    public void Every_truncation_is_refused()
    {
        var content = Entry("100644", "file", 20);
        for (var length = 1; length < content.Length; length++)
        {
            Assert.Throws<GitInvalidDataException>(() => GitTree.Parse(content.AsMemory(0, length)));
        }
    }

    [Fact]
    public void Names_that_are_not_utf8_are_preserved()
    {
        var name = new GitPath(new byte[] { 0xFF, 0xFE, (byte)'a' });

        var parsed = GitTree.Parse(GitTree.Create([new(name, GitFileMode.File, Id)]).Content);

        Assert.Equal(name, Assert.Single(parsed.Entries).Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a\0b")]
    public void Invalid_names_cannot_be_written(string name) =>
        Assert.Throws<ArgumentException>(() => GitTree.Create([new(name, GitFileMode.File, Id)]));

    [Fact]
    public void Invalid_entries_cannot_be_written()
    {
        Assert.Throws<ArgumentException>(() => GitTree.Create([new("a", GitFileMode.File, Id), new("a", GitFileMode.Directory, Id)]));
        Assert.Throws<ArgumentException>(() => GitTree.Create([new("a", GitFileMode.None, Id)]));
        Assert.Throws<ArgumentException>(() => GitTree.Create([new("a", GitFileMode.File, default)]));
        Assert.Throws<ArgumentException>(() => GitTree.Create([new("a", GitFileMode.File, Id)], GitHashAlgorithm.Sha256));
        Assert.ThrowsAny<ArgumentException>(() => GitTree.Create([new("\ud800", GitFileMode.File, Id)]));
    }

    private static byte[] Entry(string mode, string name, int idLength) =>
        [.. Encoding.UTF8.GetBytes($"{mode} {name}\0"), .. new byte[idLength]];
}
