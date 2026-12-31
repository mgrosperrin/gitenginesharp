using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Core.Tests.Packs;
using GitEngineSharp.Packs;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Objects;

public sealed class GitTreeBuilderEditTests : IDisposable
{
    private readonly TestRepository _git = new();
    private GitRepository _repository = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Random_edits_give_the_same_tree_as_Git(int seed)
    {
        var random = new Random(seed);
        var files = Enumerable.Range(0, 60).Select(_ => CreatePath()).Distinct().ToList();
        files.RemoveAll(f => files.Exists(o => o.StartsWith(f + "/", StringComparison.Ordinal)));
        var commit = await CommitAsync([.. files.Select(f => (f, $"content of {f}"))]);
        for (var round = 0; round < 15; round++)
        {
            var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);
            _git.Git("read-tree", $"{commit}");
            for (var i = random.Next(8); i >= 0; i--)
            {
                var path = random.Next(2) == 0 ? CreatePath() : files[random.Next(files.Count)];
                if (random.Next(3) == 0)
                {
                    var before = _git.Git("ls-files").Split('\n').Length;
                    _git.Git("rm", "-r", "-q", "--cached", "--ignore-unmatch", path);
                    var isRemoved = _git.Git("ls-files").Split('\n').Length != before || _git.Git("ls-files") == "";
                    Assert.Equal(isRemoved, builder.Remove(path));
                }
                else if (!HasConflict(path))
                {
                    var content = $"content {random.Next(5)}";
                    var id = builder.SetFile(path, Encoding.UTF8.GetBytes(content));
                    _git.GitWithInput(Encoding.UTF8.GetBytes(content), "hash-object", "-w", "--stdin");
                    _git.Git("update-index", "--add", "--cacheinfo", $"100644,{id},{path}");
                }
                else
                {
                    Assert.Throws<ArgumentException>(() => builder.SetFile(path, "x"u8.ToArray()));
                }
            }

            var tree = builder.Build();
            Assert.Equal(_git.Git("write-tree"), $"{tree.Id}");
            await AssertOnlyNewObjectsAsync(tree, commit);
        }

        string CreatePath() => string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => $"{(char)('a' + random.Next(4))}{(random.Next(3) == 0 ? ".x" : "")}"));

        bool HasConflict(string path)
        {
            var existing = _git.Git("ls-files").Split('\n');
            return existing.Any(e => e.StartsWith(path + "/", StringComparison.Ordinal) || path.StartsWith(e + "/", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Change_of_one_file_creates_only_what_is_needed()
    {
        var commit = await CommitAsync([.. Enumerable.Range(0, 200).Select(i => ($"d{i % 10}/e{i % 3}/f{i}", $"{i}"))]);

        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);
        Assert.True(builder.Build().IsUnchanged);
        Assert.Equal(0, builder.Build().ObjectCount);

        builder.SetFile("d1/e1/f1", "new"u8.ToArray());
        var changed = builder.Build();
        Assert.False(changed.IsUnchanged);
        Assert.Equal(4, changed.ObjectCount);

        // The same content again.
        builder.SetFile("d1/e1/f1", "1"u8.ToArray());
        Assert.True(builder.Build().IsUnchanged);
        Assert.Equal(0, builder.Build().ObjectCount);
    }

    [Fact]
    public async Task Complete_set_of_files_can_be_supplied_without_sending_everything()
    {
        (string, string)[] files = [("a/b/x", "1"), ("a/y", "2"), ("z", "3"), ("old/file", "4")];
        var commit = await CommitAsync(files);
        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);
        builder.Clear();
        foreach (var (path, content) in files)
        {
            builder.AddFile(path, Encoding.UTF8.GetBytes(content));
        }

        Assert.True(builder.Build().IsUnchanged);
        Assert.Equal(0, builder.Build().ObjectCount);

        // Without the last file, only the root changes.
        Assert.True(builder.Remove("old"));
        Assert.Equal(1, builder.Build().ObjectCount);

        builder.Clear();
        Assert.Equal("4b825dc642cb6eb9a060e54bf8d69288fbee4904", $"{builder.Build().Id}");
        Assert.Equal(1, builder.Build().ObjectCount);
    }

    [Fact]
    public async Task Mode_is_kept_unless_another_one_is_given()
    {
        _git.GitWithInput("target"u8, "hash-object", "-w", "--stdin");
        var id = _git.GitWithInput("target"u8, "hash-object", "--stdin");
        var commit = await CommitAsync([], $"100755 blob {id}\trun", $"120000 blob {id}\tlink", $"160000 commit {new string('1', 40)}\tmodule");
        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);
        builder.SetFile("run", "new"u8.ToArray());
        builder.SetFile("link", "new"u8.ToArray());

        Assert.Equal(
            [("link", GitFileMode.File), ("module", GitFileMode.Submodule), ("run", GitFileMode.Executable)],
            builder.Build().Root.Entries.Select(e => (e.Name.ToString(), e.Mode)));
        builder.SetFile("run", "new"u8.ToArray(), GitFileMode.SymbolicLink);
        Assert.Equal(GitFileMode.SymbolicLink, builder.Build().Root.Entries[2].Mode);
        Assert.Throws<ArgumentException>(() => builder.SetFile("module", "x"u8.ToArray()));
        Assert.Throws<ArgumentException>(() => builder.SetFile("module/x", "x"u8.ToArray()));
        Assert.Throws<ArgumentException>(() => builder.AddFile("run", "x"u8.ToArray()));
        Assert.True(builder.Remove("module"));
        Assert.False(builder.Remove("run/link"));
        Assert.False(builder.Remove("missing/x"));
        Assert.Throws<ArgumentException>(() => builder.Remove("a//b"));
        Assert.Equal(2, builder.Build().Root.Entries.Count);
    }

    [Fact]
    public async Task File_of_Git_LFS_is_not_replaced_silently()
    {
        const string Pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393\nsize 12345\n";
        var commit = await CommitAsync(("big.bin", Pointer), ("text", "elsewhere"));
        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);

        var error = Assert.Throws<GitFeatureNotSupportedException>(() => builder.SetFile("big.bin", "content"u8.ToArray()));
        Assert.Equal(GitFeature.Lfs, error.Feature);
        Assert.True(builder.Build().IsUnchanged);

        // Even if everything was removed first, and even with a content that the commit has elsewhere.
        Assert.False(builder.IsAddFileSupported("big.bin"));
        Assert.True(builder.IsAddFileSupported("other"));
        Assert.True(builder.IsAddFileSupported("big.bin/x"));
        builder.Clear();
        Assert.Throws<GitFeatureNotSupportedException>(() => builder.SetFile("big.bin", "content"u8.ToArray()));
        Assert.Throws<GitFeatureNotSupportedException>(() => builder.AddFile("big.bin", "elsewhere"u8.ToArray()));
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(
            async () => await builder.AddFileAsync("big.bin", 1, _ => new(new MemoryStream([1])), cancellationToken: Cancellation));
        Assert.Empty(builder.Build().Root.Entries);

        // Another pointer is a valid change.
        builder.SetFile("big.bin", Encoding.UTF8.GetBytes(Pointer.Replace("12345", "1", StringComparison.Ordinal)));
        Assert.Throws<GitFeatureNotSupportedException>(() => builder.SetFile("big.bin", "content"u8.ToArray()));

        // The caller can choose to store the file in Git.
        var ignoring = GitTreeBuilder.FromCommit(
            _repository, commit, new GitRepositoryOptions { Lfs = GitUnsupportedFeatureBehavior.Ignore }, Cancellation);
        Assert.True(ignoring.IsAddFileSupported("big.bin"));
        ignoring.SetFile("big.bin", "content"u8.ToArray());
        Assert.False(ignoring.Build().IsUnchanged);
    }

    [Fact]
    public async Task Dangerous_directory_can_be_kept_but_not_changed()
    {
        var blob = _git.GitWithInput("x"u8, "hash-object", "-w", "--stdin");
        var hostile = _git.GitWithInput(Encoding.UTF8.GetBytes($"100644 blob {blob}\t.git\n"), "mktree");
        var commit = await CommitAsync([], $"040000 tree {hostile}\tdirectory", $"100644 blob {blob}\tfile");
        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);

        Assert.Throws<GitInvalidDataException>(() => builder.SetFile("directory/x", "x"u8.ToArray()));
        builder.SetFile("file", "y"u8.ToArray());
        Assert.Equal(hostile, $"{builder.Build().Root.Entries[0].Id}");

        // Nothing of the dangerous directory remains if it is removed first.
        Assert.True(builder.Remove("directory"));
        Assert.Single(builder.Build().Root.Entries);
        builder.AddFile("directory/x", "x"u8.ToArray());
        Assert.Equal(2, builder.Build().Root.Entries.Count);
    }

    [Fact]
    public async Task Failure_changes_nothing()
    {
        // The directory "a/missing" cannot be read.
        var blob = _git.GitWithInput("x"u8, "hash-object", "-w", "--stdin");
        var parent = _git.GitWithInput(Encoding.UTF8.GetBytes($"040000 tree {new string('1', 40)}\tmissing\n"), "mktree", "--missing");
        var commit = await CommitAsync([], $"040000 tree {parent}\ta", $"100644 blob {blob}\tfile");
        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);

        Assert.Throws<GitObjectNotFoundException>(() => builder.AddFile("a/missing/x", "x"u8.ToArray()));
        Assert.True(builder.Build().IsUnchanged);
        builder.Remove("a");
        var before = builder.Build().Id;
        Assert.True(builder.IsAddFileSupported("a/missing/x"));
        Assert.Throws<GitObjectNotFoundException>(() => builder.AddFile("a/missing/x", "x"u8.ToArray()));
        Assert.Throws<GitObjectNotFoundException>(() => builder.AddExisting("a/missing/x", GitFileMode.File, ObjectId.Parse(blob)));
        Assert.Equal(before, builder.Build().Id);
    }

    [Fact]
    public async Task Content_added_then_moved_is_sent()
    {
        var commit = await CommitAsync(("file", "1"));
        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);
        var id = builder.AddFile("a", "new"u8.ToArray());
        builder.AddExisting("b", GitFileMode.File, id);
        builder.Remove("a");

        Assert.Contains(builder.Build().Objects, o => o.Id == id);
        builder.Remove("b");
        Assert.True(builder.Build().IsUnchanged);
        Assert.Equal(0, builder.Build().ObjectCount);
    }

    [Fact]
    public async Task Large_directory_is_replaced_in_linear_time()
    {
        const int Count = 20_000;
        var content = "x"u8.ToArray();
        var blob = _git.GitWithInput(content, "hash-object", "-w", "--stdin");
        var commit = await CommitAsync([], [.. Enumerable.Range(0, Count).Select(i => $"100644 blob {blob}\tf{i}")]);
        var builder = GitTreeBuilder.FromCommit(_repository, commit, cancellationToken: Cancellation);
        builder.Clear();

        var time = Stopwatch.StartNew();
        for (var i = 0; i < Count; i++)
        {
            builder.SetFile($"f{i}", content);
        }

        Assert.True(builder.Build().IsUnchanged);
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    public void Dispose()
    {
        _repository?.Dispose();
        _git.Dispose();
    }

    private async Task<ObjectId> CommitAsync(params (string Path, string Content)[] files) => await CommitAsync(files, []);

    private async Task<ObjectId> CommitAsync((string Path, string Content)[] files, params string[] entries)
    {
        foreach (var (path, content) in files)
        {
            var id = _git.GitWithInput(Encoding.UTF8.GetBytes(content), "hash-object", "-w", "--stdin");
            _git.Git("update-index", "--add", "--cacheinfo", $"100644,{id},{path}");
        }

        var tree = files.Length > 0
            ? _git.Git("write-tree")
            : _git.GitWithInput(Encoding.UTF8.GetBytes(string.Join('\n', entries) + "\n"), "mktree", "--missing");
        var commit = ObjectId.Parse(_git.Git("commit-tree", "-m", "m", tree));
        var objects = _git.Git("cat-file", "--batch-all-objects", "--batch-check=%(objectname)");
        var pack = _git.Run(Encoding.UTF8.GetBytes(objects + "\n"), "pack-objects", "-q", "--stdout");
        _repository = new GitRepository(GitHashAlgorithm.Sha1);
        var limits = new PackLimits(1 << 30, 1 << 30, 1 << 30, 1 << 30);
        var received = await ((MemoryObjectStore)_repository.Objects).ReceiveAsync(PipeReader.Create(new MemoryStream(pack)), limits, Cancellation);
        ((MemoryObjectStore)_repository.Objects).Add(received, received.Entries.Keys, new HashSet<ObjectId>());
        return commit;
    }

    /// <summary>Checks that the original commit and the new objects are enough, and that none of these is superfluous.</summary>
    private async Task AssertOnlyNewObjectsAsync(GitTreeSnapshot tree, ObjectId commit)
    {
        if (tree.ObjectCount > 0)
        {
            _git.Run(await PackWriterTests.WriteAsync([.. tree.Objects], GitHashAlgorithm.Sha1), "index-pack", "--strict", "--stdin");
        }

        // A content that is elsewhere in the original commit can be sent again: this directory was not read.
        string[] List(params string[] revisions) => [.. _git.Git(["rev-list", "--objects", "--no-object-names", .. revisions])
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal)];
        var sent = tree.Objects.Select(o => o.Id.ToString()).ToHashSet();
        var (all, original) = (List($"{tree.Id}").ToHashSet(), List($"{commit}").ToHashSet());
        Assert.Superset(all.Except(original).ToHashSet(), sent);
        Assert.Subset(all, sent);
    }
}
