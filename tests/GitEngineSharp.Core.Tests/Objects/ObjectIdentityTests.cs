using System.Text;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Objects;

/// <summary>The objects written here have the same IDs as those of the official Git, and each reads the other's.</summary>
public class ObjectIdentityTests
{
    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public void Blobs_have_the_same_id_as_with_git(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        foreach (var size in new[] { 0, 1, 1000, 100_000 })
        {
            var content = new byte[size];
            new Random(size).NextBytes(content);

            Assert.Equal(
                repository.GitWithInput(content, "hash-object", "--stdin"),
                GitBlob.Create(content, algorithm).Id.ToString());
        }
    }

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public void Trees_have_the_same_id_as_with_git(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        var blob = ObjectId.Parse(repository.GitWithInput("x"u8, "hash-object", "-w", "--stdin"));
        var empty = ObjectId.Parse(repository.GitWithInput([], "mktree"));
        var commit = GitBlob.Create("A commit missing from the repository, as for any submodule"u8.ToArray(), algorithm).Id;
        GitTreeEntry[] entries =
        [
            new("a0", GitFileMode.File, blob),
            new("a", GitFileMode.Directory, empty),
            new("a.b", GitFileMode.Executable, blob),
            new("a-b", GitFileMode.SymbolicLink, blob),
            new("ab", GitFileMode.Directory, empty),
            new("\u00e9t\u00e9", GitFileMode.File, blob),
            new("sub", GitFileMode.Submodule, commit),
            new("Z", GitFileMode.File, blob),
        ];
        var input = string.Concat(entries.Select(e =>
            $"{Convert.ToString((int)e.Mode, 8)} {(e.Mode == GitFileMode.Directory ? "tree" : e.Mode == GitFileMode.Submodule ? "commit" : "blob")} {e.Id}\t{e.Name}\0"));

        var expected = repository.GitWithInput(Encoding.UTF8.GetBytes(input), "mktree", "-z");
        var tree = GitTree.Create(entries, algorithm);

        Assert.Equal(expected, tree.Id.ToString());
        Assert.Equal(["Z", "a-b", "a.b", "a", "a0", "ab", "sub", "\u00e9t\u00e9"], tree.Entries.Select(e => e.Name.ToString()));

        var parsed = GitTree.Parse(repository.Run([], "cat-file", "tree", expected), algorithm);
        Assert.Equal(tree.Id, parsed.Id);
        Assert.Equal(tree.Entries, parsed.Entries);
        Assert.Equal(
            repository.Git("ls-tree", "--name-only", "-z", expected).TrimEnd('\0').Split('\0'),
            parsed.Entries.Select(e => e.Name.ToString()));
    }

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public void Commits_have_the_same_id_as_with_git(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        var tree = ObjectId.Parse(repository.GitWithInput([], "mktree"));
        var when = new DateTimeOffset(2023, 11, 14, 23, 13, 20, TimeSpan.FromHours(1));
        var author = new GitIdentity("Author", "author@example.com", when);
        var committer = new GitIdentity("Committer", "committer@example.com", when);

        var first = GitCommit.Create(tree, [], author, committer, "First\n\nd\u00e9tail");
        var second = GitCommit.Create(tree, [first.Id], author, committer, "Second\n");
        var merge = GitCommit.Create(tree, [second.Id, first.Id], author, committer, "");

        Assert.Equal(repository.GitWithInput("First\n\nd\u00e9tail\n"u8, "commit-tree", $"{tree}"), first.Id.ToString());
        Assert.Equal(repository.Git("commit-tree", $"{tree}", "-p", $"{first.Id}", "-m", "Second"), second.Id.ToString());
        Assert.Equal(
            repository.GitWithInput([], "commit-tree", $"{tree}", "-p", $"{second.Id}", "-p", $"{first.Id}"),
            merge.Id.ToString());

        var parsed = GitCommit.Parse(repository.Run([], "cat-file", "commit", $"{merge.Id}"), algorithm);
        Assert.Equal(merge.Id, parsed.Id);
        Assert.Equal([second.Id, first.Id], parsed.ParentIds);
        Assert.Equal(author, parsed.Author);
        Assert.Equal(when, parsed.Committer.When);
        Assert.Equal(when.Offset, parsed.Committer.When.Offset);
    }

    [Theory]
    [InlineData("A", 0)]
    [InlineData(" \"Jean  D.\" ", -90)]
    [InlineData(".a'b'", 840)]
    [InlineData("\u00a0n\u00a0", -720)]
    public void Identities_are_cleaned_up_and_dated_as_in_git(string name, int offset)
    {
        using var repository = new TestRepository();
        var tree = ObjectId.Parse(repository.GitWithInput([], "mktree"));
        var identity = new GitIdentity(name, " a@x ", DateTimeOffset.FromUnixTimeSeconds(1700000000).ToOffset(TimeSpan.FromMinutes(offset)));
        var commit = GitCommit.Create(tree, [], identity, identity, "m");

        foreach (var role in new[] { "AUTHOR", "COMMITTER" })
        {
            repository.Environment[$"GIT_{role}_NAME"] = name;
            repository.Environment[$"GIT_{role}_EMAIL"] = " a@x ";
            repository.Environment[$"GIT_{role}_DATE"] =
                $"1700000000 {(offset < 0 ? '-' : '+')}{Math.Abs(offset) / 60:00}{Math.Abs(offset) % 60:00}";
        }

        Assert.Equal(repository.Git("commit-tree", $"{tree}", "-m", "m"), commit.Id.ToString());
    }
}
