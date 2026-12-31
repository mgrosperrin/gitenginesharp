using System.Text;

namespace GitEngineSharp.Core.Tests.Diff;

public sealed class GetChangesTests
{
    private static readonly string[] _names = ["a", "a.b", "a-b", "a0", "b", "é"];

    private static readonly GitDiffOptions _withoutRenames = new() { RenameDetection = GitRenameDetection.None };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1, GitHashAlgorithm.Sha1)]
    [InlineData(2, GitHashAlgorithm.Sha256)]
    public void Random_trees_give_the_changes_of_Git(int seed, GitHashAlgorithm algorithm)
    {
        using var sample = new TreeSample(algorithm);
        var random = new Random(seed);
        var files = new Dictionary<string, TestFile>();
        var ids = sample.Create(Enumerable.Range(0, 300).Select(_ => files = ChangeFiles(random, files, sample.Repository.HashAlgorithm)));
        var pairs = ids.Skip(1).Select((id, i) => (ids[random.Next(Math.Max(0, i - 3), i + 1)], id)).ToList();

        var expected = sample.CompareWithGit(pairs);
        Assert.Equal(expected, pairs.Select(p => sample.Compare(p.Item1, p.id, _withoutRenames)));
        Assert.True(expected.Count(e => e.Contains(" T\t", StringComparison.Ordinal)) > 10);

        string[] selections = ["a", "a/", "a/a", "a/b/", "b/a.b/a", "a a/b", "a/ a", "a0/a a/a/a b", "missing", "é/é"];
        foreach (var paths in selections)
        {
            var options = new GitDiffOptions { RenameDetection = GitRenameDetection.None, Paths = [.. paths.Split(' ').Select(GitPath.FromString)] };
            Assert.Equal(sample.CompareWithGit(pairs, [.. $"-- {paths}".Split(' ')]), pairs.Select(p => sample.Compare(p.Item1, p.id, options)));
        }
    }

    [Fact]
    public void Empty_tree_does_not_need_to_be_in_the_repository()
    {
        using var repository = new GitRepository(GitHashAlgorithm.Sha1);
        var empty = GitTree.Create([]).Id;
        Assert.Empty(repository.GetChanges(null, empty, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Commits_tags_trees_and_nothing_can_be_compared()
    {
        using var sample = new TreeSample();
        var ids = sample.Create([new Dictionary<string, TestFile> { ["d/a"] = "1", ["b"] = "2" }, new Dictionary<string, TestFile> { ["d/a"] = "1", ["b"] = "3" }]);
        var tree = sample.Repository.ReadCommit(ids[0], Cancellation).TreeId;
        sample.Git.Git("tag", "-a", "-m", "m", "first", $"{ids[0]}");
        sample.Git.Git("tag", "-a", "-m", "m", "second", "first");
        var tag = ObjectId.Parse(sample.Git.Git("rev-parse", "second"));

        var change = Assert.Single(sample.Repository.GetChanges(ids[0], ids[1], cancellationToken: Cancellation));
        Assert.Equal((GitChangeKind.Modified, "b", "b", "b"), (change.Kind, change.Path, change.Old!.Value.Path, change.New!.Value.Path));
        Assert.Equal("3", Encoding.UTF8.GetString(sample.Repository.ReadBlob(change.New.Value.Id, Cancellation).Content.Span));
        Assert.Equal(sample.Compare(ids[0], ids[1]), sample.Compare(tree, ids[1]));
        Assert.Equal(sample.Compare(ids[0], ids[1]), sample.Compare(tag, ids[1]));
        Assert.Empty(sample.Repository.GetChanges(tag, tree, cancellationToken: Cancellation));
        Assert.Empty(sample.Repository.GetChanges(null, null, cancellationToken: Cancellation));

        var added = sample.Repository.GetChanges(null, tree, cancellationToken: Cancellation);
        Assert.Equal("Added b, Added d/a", Describe(added));
        Assert.All(added, c => Assert.Null(c.Old));
        var deleted = sample.Repository.GetChanges(tree, null, cancellationToken: Cancellation);
        Assert.Equal("Deleted b, Deleted d/a", Describe(deleted));
        Assert.All(deleted, c => Assert.Null(c.New));
    }

    [Fact]
    public void Names_that_are_not_text_are_kept()
    {
        using var sample = new TreeSample();
        var blob = sample.Git.GitWithInput("1"u8, "hash-object", "-w", "--stdin");
        var tree = CreateTree(sample, ("100644", "\xff\n\t\"", blob));

        var change = Assert.Single(sample.Repository.GetChanges(null, tree, cancellationToken: Cancellation));

        Assert.Equal("ff0a0922", Convert.ToHexStringLower(change.Path.Bytes));
    }

    [Fact]
    public void Hostile_trees_give_the_changes_of_Git()
    {
        using var sample = new TreeSample();
        string[] contents = ["1", "2"];
        var blobs = contents.Select(c => sample.Git.GitWithInput(Encoding.UTF8.GetBytes(c), "hash-object", "-w", "--stdin")).ToArray();
        var random = new Random(1);
        string[] names = ["a", "b", "c", "..", ".git", "a.b"];
        var inner = CreateTree(sample, ("100644", "a", blobs[0]));

        for (var i = 0; i < 60; i++)
        {
            var (old, @new) = (CreateRandom(), CreateRandom());
            var expected = sample.Git.Git("diff-tree", "-r", "--raw", "--no-abbrev", $"{old}", $"{@new}");
            Assert.Equal(expected, sample.Compare(old, @new, _withoutRenames).TrimEnd('\n'));
        }

        // Unsorted, with duplicates and old modes.
        ObjectId CreateRandom() => CreateTree(sample, [.. Enumerable.Range(0, random.Next(6)).Select(_ => random.Next(4) == 0
            ? ("40000", names[random.Next(names.Length)], $"{inner}")
            : (random.Next(3) switch { 0 => "100664", 1 => "100755", _ => "100644" }, names[random.Next(names.Length)], blobs[random.Next(2)]))]);
    }

    [Fact]
    public void Name_with_a_separator_is_not_taken_for_a_directory()
    {
        using var sample = new TreeSample();
        var blob = sample.Git.GitWithInput("1"u8, "hash-object", "-w", "--stdin");
        var directory = CreateTree(sample, ("40000", "a", $"{CreateTree(sample, ("100644", "b", blob))}"));
        var file = CreateTree(sample, ("100644", "a/", blob));

        var changes = sample.Repository.GetChanges(directory, file, _withoutRenames, Cancellation);

        Assert.Equal("Deleted a/b, Added a/", Describe(changes));
    }

    [Fact]
    public void Small_repository_that_describes_billions_of_files_is_refused()
    {
        using var sample = new TreeSample();
        var blob = sample.Git.GitWithInput("1"u8, "hash-object", "-w", "--stdin");
        var full = CreateTree(sample, ("100644", "f", blob));
        var empty = CreateTree(sample);
        for (var i = 0; i < 12; i++)
        {
            full = CreateTree(sample, [.. Enumerable.Range(0, 10).Select(n => ("40000", $"{n}", $"{full}"))]);
            empty = CreateTree(sample, [.. Enumerable.Range(0, 10).Select(n => ("40000", $"{n}", $"{empty}"))]);
        }

        foreach (var tree in new[] { full, empty })
        {
            var comparer = new GitEngineSharp.Diff.TreeComparer(sample.Repository, 1_000_000);
            Assert.Throws<GitException>(() => comparer.Compare(null, tree, GitEngineSharp.Diff.PathSelection.All, Cancellation));
        }

        Assert.Empty(sample.Repository.GetChanges(full, full, cancellationToken: Cancellation));
    }

    [Fact]
    public void Deep_directories_do_not_overflow_the_stack()
    {
        using var sample = new TreeSample();
        var blob = sample.Git.GitWithInput("1"u8, "hash-object", "-w", "--stdin");
        var files = new Dictionary<string, TestFile> { [string.Concat(Enumerable.Repeat("d/", 1500)) + "f"] = "1" };

        var change = Assert.Single(sample.Repository.GetChanges(null, sample.Create([files])[0], cancellationToken: Cancellation));

        Assert.Equal((3001, blob), (change.Path.Bytes.Length, $"{change.New!.Value.Id}"));
    }

    [Fact]
    public void Invalid_requests_are_refused()
    {
        using var sample = new TreeSample();
        var blob = ObjectId.Parse(sample.Git.GitWithInput("1"u8, "hash-object", "-w", "--stdin"));
        var missing = ObjectId.Parse(new string('1', 40));
        var incomplete = CreateTree(sample, ("40000", "d", $"{missing}"));
        var wrong = CreateTree(sample, ("40000", "d", $"{blob}"));

        Assert.Throws<GitException>(() => sample.Repository.GetChanges(null, blob, cancellationToken: Cancellation));
        Assert.Throws<GitException>(() => sample.Repository.GetChanges(null, wrong, cancellationToken: Cancellation));
        Assert.Throws<GitObjectNotFoundException>(() => sample.Repository.GetChanges(missing, null, cancellationToken: Cancellation));
        Assert.Throws<GitObjectNotFoundException>(() => sample.Repository.GetChanges(null, incomplete, cancellationToken: Cancellation));
        Assert.Throws<GitException>(() => sample.Repository.GetChanges(blob, blob, cancellationToken: Cancellation));
        Assert.Throws<GitObjectNotFoundException>(() => sample.Repository.GetChanges(missing, missing, cancellationToken: Cancellation));
        Assert.Throws<ArgumentNullException>(() => sample.Repository.GetChanges(null, null, new GitDiffOptions { Paths = null! }, Cancellation));
        foreach (var path in new[] { "", "/", "/a", "a//b", "../a", "a/." })
        {
            Assert.Throws<ArgumentException>(() => sample.Repository.GetChanges(null, null, new GitDiffOptions { Paths = [path] }, Cancellation));
        }
    }

    private static string Describe(IEnumerable<GitFileChange> changes) => string.Join(", ", changes.Select(c => $"{c.Kind} {c.Path}"));

    /// <summary>Changes some files: contents, modes, and files replaced by directories or the reverse.</summary>
    private static Dictionary<string, TestFile> ChangeFiles(Random random, Dictionary<string, TestFile> files, GitHashAlgorithm algorithm)
    {
        var result = new Dictionary<string, TestFile>(files);
        for (var i = random.Next(1, 8); i > 0; i--)
        {
            var path = string.Join('/', Enumerable.Range(0, random.Next(1, 5)).Select(_ => _names[random.Next(_names.Length)]));
            foreach (var other in result.Keys.Where(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal) || path.StartsWith(k + "/", StringComparison.Ordinal)).ToList())
            {
                result.Remove(other);
            }

            var content = Encoding.UTF8.GetBytes($"{random.Next(4)}");
            _ = random.Next(8) switch
            {
                0 => result.Remove(path),
                1 => result.TryAdd(path, new TestFile("120000", content)),
                2 => result.TryAdd(path, new TestFile("160000", Encoding.UTF8.GetBytes(new string(random.Next(2) == 0 ? '1' : '2', algorithm == GitHashAlgorithm.Sha1 ? 40 : 64)))),
                3 => result.TryAdd(path, new TestFile("100755", content)),
                _ => result.TryAdd(path, new TestFile("100644", content)),
            };
        }

        return result;
    }

    /// <summary>Writes a tree that Git would not create. The names are in Latin-1.</summary>
    private static ObjectId CreateTree(TreeSample sample, params (string Mode, string Name, string Id)[] entries)
    {
        byte[] content = [.. entries.SelectMany(e => (byte[])[.. Encoding.Latin1.GetBytes($"{e.Mode} {e.Name}\0"), .. Convert.FromHexString(e.Id)])];
        return ObjectId.Parse(sample.Git.GitWithInput(content, "hash-object", "-t", "tree", "-w", "--literally", "--stdin"));
    }
}
