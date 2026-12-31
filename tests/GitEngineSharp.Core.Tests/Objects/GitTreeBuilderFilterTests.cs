using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Packs;
using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Objects;

/// <summary>Files that the ".gitattributes" files of the tree assign to a filter.</summary>
public sealed class GitTreeBuilderFilterTests : IDisposable
{
    private const string Pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393\nsize 12345\n";

    private static readonly GitRepositoryOptions IgnoreLfs = new() { Lfs = GitUnsupportedFeatureBehavior.Ignore };
    private static readonly GitRepositoryOptions IgnoreFilters = new() { ExternalFilters = GitUnsupportedFeatureBehavior.Ignore };

    private readonly TestRepository _git = new();
    private readonly List<GitRepository> _repositories = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _repositories.ForEach(r => r.Dispose());
        _git.Dispose();
    }

    [Theory]
    [InlineData("lfs", GitFeature.Lfs)]
    [InlineData("other", GitFeature.ExternalFilter)]
    [InlineData("LFS", GitFeature.ExternalFilter)]
    public void New_file_that_needs_a_filter_is_refused(string filter, GitFeature feature)
    {
        var builder = new GitTreeBuilder();
        Add(builder, ".gitattributes", $"*.bin filter={filter}");

        Assert.False(builder.IsAddFileSupported("a/x.bin"));
        Assert.True(builder.IsAddFileSupported("a/x.txt"));
        var error = Assert.Throws<GitFeatureNotSupportedException>(() => Add(builder, "a/x.bin", "x"));
        Assert.Equal(feature, error.Feature);
        Assert.Equal($"the attribute 'filter={filter}' of 'a/x.bin'", error.DetectedBy);
        Assert.Contains("GitRepositoryOptions.", error.Advice, StringComparison.Ordinal);
        Assert.Throws<GitFeatureNotSupportedException>(() => builder.SetFile("a/x.bin", "x"u8.ToArray()));

        // Nothing was changed.
        Assert.True(builder.IsBuildSupported);
        Assert.Single(builder.Build().Root.Entries);
        Add(builder, "a/x.txt", "x");
        Assert.Equal(2, builder.Build().Root.Entries.Count);
    }

    [Fact]
    public void Attributes_added_after_the_file_are_checked_when_the_tree_is_built()
    {
        var builder = new GitTreeBuilder();
        Add(builder, "a/x.bin", "x");
        Assert.True(builder.IsBuildSupported);
        Add(builder, "a/.gitattributes", "*.bin filter=lfs");

        Assert.False(builder.IsBuildSupported);
        Assert.Equal(GitFeature.Lfs, Assert.Throws<GitFeatureNotSupportedException>(builder.Build).Feature);

        // The state of the whole tree matters, not the order of the changes.
        builder.SetFile("a/.gitattributes", "*.bin -filter"u8.ToArray());
        Assert.True(builder.IsAddFileSupported("a/y.bin"));
        Assert.True(builder.IsBuildSupported);
        builder.Build();
        builder.SetFile("a/.gitattributes", "* filter=x"u8.ToArray());
        Assert.False(builder.IsBuildSupported);
        Assert.True(builder.Remove("a/.gitattributes"));
        Assert.True(builder.IsAddFileSupported("a/y.bin"));
        builder.Build();
    }

    [Fact]
    public void Attributes_file_can_apply_to_itself()
    {
        var builder = new GitTreeBuilder();
        Add(builder, ".gitattributes", "* filter=x");
        Assert.False(builder.IsBuildSupported);
        Assert.Contains("'.gitattributes'", Assert.Throws<GitFeatureNotSupportedException>(builder.Build).Message, StringComparison.Ordinal);

        // It can still be corrected.
        Assert.True(builder.IsAddFileSupported(".gitattributes"));
        builder.SetFile(".gitattributes", "* filter=x\n.gitattributes -filter"u8.ToArray());
        builder.Build();
    }

    [Fact]
    public async Task What_Git_LFS_would_store_is_accepted()
    {
        var builder = new GitTreeBuilder();
        Add(builder, ".gitattributes", "*.bin filter=lfs\n*.x filter=other");
        Add(builder, "pointer.bin", Pointer);
        Add(builder, "empty.bin", "");
        var pointer = Encoding.UTF8.GetBytes(Pointer);
        await builder.AddFileAsync("stream.bin", pointer.Length, _ => new(new MemoryStream(pointer)), cancellationToken: Cancellation);
        builder.AddFile("link.bin", "target"u8.ToArray(), GitFileMode.SymbolicLink);
        builder.AddExisting("existing.bin", GitFileMode.File, ObjectId.Parse(new string('1', 40)));
        Assert.Equal(6, builder.Build().Root.Entries.Count);

        // Another filter could change them.
        Assert.Throws<GitFeatureNotSupportedException>(() => Add(builder, "pointer.x", Pointer));
        Assert.Throws<GitFeatureNotSupportedException>(() => Add(builder, "empty.x", ""));
    }

    [Fact]
    public async Task Attributes_and_files_can_be_streams()
    {
        var builder = new GitTreeBuilder();
        var attributes = Encoding.UTF8.GetBytes($"# {new string('x', 2000)}\n*.bin filter=lfs");
        await builder.AddFileAsync(".gitattributes", attributes.Length, _ => new(new MemoryStream(attributes)), cancellationToken: Cancellation);
        var large = new byte[5000];

        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(
            async () => await builder.AddFileAsync("a.bin", large.Length, _ => new(new MemoryStream(large)), cancellationToken: Cancellation));
        await builder.AddFileAsync("a.txt", large.Length, _ => new(new MemoryStream(large)), cancellationToken: Cancellation);
        Assert.Equal(2, builder.Build().ObjectCount - 1);
    }

    [Fact]
    public void Options_ignore_each_feature()
    {
        foreach (var (options, name, other) in new[] { (IgnoreLfs, "a.bin", "a.x"), (IgnoreFilters, "a.x", "a.bin") })
        {
            var builder = new GitTreeBuilder(options: options);
            Add(builder, ".gitattributes", "*.bin filter=lfs\n*.x filter=other");
            Assert.True(builder.IsAddFileSupported(name));
            Assert.Equal(GitBlob.Create("x"u8.ToArray()).Id, Add(builder, name, "x"));
            Assert.True(builder.IsBuildSupported);
            builder.Build();

            Assert.False(builder.IsAddFileSupported(other));
            Assert.Throws<GitFeatureNotSupportedException>(() => Add(builder, other, "x"));
        }
    }

    [Fact]
    public async Task Only_new_and_changed_files_of_a_commit_are_checked()
    {
        var (repository, commit) = await CommitAsync(
            (".gitattributes", "*.bin filter=other"), ("a/raw.bin", "raw"), ("b/c/f.txt", "text"), ("b/.gitattributes", "*.txt filter=lfs"));
        var builder = GitTreeBuilder.FromCommit(repository, commit, cancellationToken: Cancellation);

        // Directories that are not open yet have attributes too.
        Assert.False(builder.IsAddFileSupported("b/c/g.txt"));
        Assert.False(builder.IsAddFileSupported("a/new.bin"));
        Assert.Throws<GitFeatureNotSupportedException>(() => builder.SetFile("b/c/g.txt", "x"u8.ToArray()));

        // The content of the commit is accepted at the same place, even after everything was removed, but not elsewhere.
        builder.SetFile("a/raw.bin", "raw"u8.ToArray(), GitFileMode.Executable);
        builder.SetFile("a/f", "raw"u8.ToArray());
        builder.Build();
        Assert.Throws<GitFeatureNotSupportedException>(() => builder.SetFile("a/raw.bin", "changed"u8.ToArray()));
        Assert.Throws<GitFeatureNotSupportedException>(() => builder.SetFile("a/copy.bin", "raw"u8.ToArray()));
        builder.Clear();
        Assert.True(builder.IsAddFileSupported("a/new.bin"));
        Add(builder, "a/new.bin", "x");
        Add(builder, "a/raw.bin", "raw");
        builder.Build();
        Add(builder, ".gitattributes", "*.bin filter=other");
        Assert.Contains("a/new.bin", Assert.Throws<GitFeatureNotSupportedException>(builder.Build).Message, StringComparison.Ordinal);
        builder.Remove("a/new.bin");
        builder.Build();
    }

    [Fact]
    public async Task Missing_attributes_file_is_an_error_only_where_it_applies()
    {
        var missing = ObjectId.Parse(new string('1', 40));
        var builder = new GitTreeBuilder();
        builder.AddExisting("a/.gitattributes", GitFileMode.File, missing);
        Add(builder, "b/f", "x");
        builder.Build();

        // The property does not throw. It does not know any obstacle.
        Assert.True(builder.IsAddFileSupported("a/b/f"));
        var error = Assert.Throws<GitObjectNotFoundException>(() => Add(builder, "a/b/f", "x"));
        Assert.Equal(missing, error.ObjectId);

        builder.Clear();
        Add(builder, "a/b/f", "x");
        builder.AddExisting("a/.gitattributes", GitFileMode.File, missing);
        Assert.True(builder.IsBuildSupported);
        Assert.Throws<GitObjectNotFoundException>(builder.Build);

        // Nothing must be read if all the filters are ignored.
        var ignoring = new GitTreeBuilder(options: IgnoreLfs with { ExternalFilters = GitUnsupportedFeatureBehavior.Ignore });
        ignoring.AddExisting(".gitattributes", GitFileMode.File, missing);
        Add(ignoring, "f", "x");
        ignoring.Build();

        // The same for a commit whose attributes were not received.
        var tree = _git.GitWithInput(Encoding.UTF8.GetBytes($"100644 blob {missing}\t.gitattributes\n"), "mktree", "--missing");
        var (repository, commit) = await ReceiveAsync(tree);
        var edit = GitTreeBuilder.FromCommit(repository, commit, cancellationToken: Cancellation);
        Assert.Throws<GitObjectNotFoundException>(() => edit.SetFile("f", "x"u8.ToArray()));
        Assert.True(edit.Build().IsUnchanged);
        edit.SetFile(".gitattributes", "* text"u8.ToArray());
        edit.SetFile("f", "x"u8.ToArray());
        edit.Build();
    }

    [Fact]
    public void Random_trees_are_refused_when_Git_would_call_a_filter()
    {
        var random = new Random(11);
        string[] directories = ["", "a/", "b/", "a/b/"];
        string[] patterns = ["*", "*.x", "a", "/a/*", "b/**", "**/b/*.y", "a/b/f.x", "f*"];
        string[] values = ["filter=lfs", "filter=o", "-filter", "!filter", "filter", "m", "binary", "text"];
        var refused = 0;
        for (var round = 0; round < 40; round++)
        {
            var builder = new GitTreeBuilder();
            foreach (var directory in directories)
            {
                var file = Path.Join(_git.Path, directory, ".gitattributes");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.Delete(file);
                if (random.Next(2) == 0)
                {
                    var lines = Enumerable.Range(0, random.Next(1, 4)).Select(_ => $"{Pick(patterns)} {Pick(values)}");
                    var content = (directory.Length == 0 ? "[attr]m filter=o\n" : "") + string.Join('\n', lines.Append(".gitattributes !filter"));
                    File.WriteAllText(file, content);
                    Add(builder, $"{directory}.gitattributes", content);
                }
            }

            var paths = Enumerable.Range(0, 5).Select(_ => $"{Pick(directories)}f{random.Next(3)}.{Pick(["x", "y"])}").Distinct().ToArray();
            foreach (var line in _git.Git(["check-attr", "filter", "--", .. paths]).Split('\n'))
            {
                var fields = line.Split(": ");
                var isRefused = fields[2] is not ("unspecified" or "unset" or "set");
                Assert.Equal(isRefused, !builder.IsAddFileSupported(fields[0]));
                refused += isRefused ? 1 : 0;
                if (!isRefused)
                {
                    Add(builder, fields[0], "x");
                }
            }

            builder.Build();
        }

        Assert.InRange(refused, 20, 140);

        string Pick(string[] choices) => choices[random.Next(choices.Length)];
    }

    [Fact]
    public void Many_files_are_checked_quickly()
    {
        var builder = new GitTreeBuilder();
        Add(builder, ".gitattributes", string.Concat(Enumerable.Range(0, 100).Select(i => $"*.x{i} filter=lfs\n")));
        var time = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++)
        {
            Add(builder, $"directory{i % 100}/f{i}", "x");
        }

        builder.Build();
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Removing_files_does_not_read_the_attributes_again()
    {
        var builder = new GitTreeBuilder();
        Add(builder, ".gitattributes", string.Concat(Enumerable.Range(0, 100_000).Select(i => $"/a{i} filter=lfs\n")));
        var time = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
        {
            Add(builder, "b/f", "x");
            Assert.True(builder.Remove("b/f"));
        }

        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));

        // A directory can contain attributes files.
        Add(builder, "b/.gitattributes", "* filter=other\n.gitattributes -filter");
        Assert.False(builder.IsAddFileSupported("b/f"));
        Assert.True(builder.Remove("b"));
        Assert.True(builder.IsAddFileSupported("b/f"));
    }

    private static ObjectId Add(GitTreeBuilder builder, string path, string content) => builder.AddFile(path, Encoding.UTF8.GetBytes(content));

    private async Task<(GitRepository Repository, ObjectId Commit)> CommitAsync(params (string Path, string Content)[] files)
    {
        foreach (var (path, content) in files)
        {
            var id = _git.GitWithInput(Encoding.UTF8.GetBytes(content), "hash-object", "-w", "--stdin");
            _git.Git("update-index", "--add", "--cacheinfo", $"100644,{id},{path}");
        }

        return await ReceiveAsync(_git.Git("write-tree"));
    }

    private async Task<(GitRepository Repository, ObjectId Commit)> ReceiveAsync(string tree)
    {
        var commit = ObjectId.Parse(_git.Git("commit-tree", "-m", "m", tree));
        var objects = _git.Git("cat-file", "--batch-all-objects", "--batch-check=%(objectname)");
        var pack = _git.Run(Encoding.UTF8.GetBytes(objects + "\n"), "pack-objects", "-q", "--stdout");
        var repository = new GitRepository(GitHashAlgorithm.Sha1);
        _repositories.Add(repository);
        var limits = new PackLimits(1 << 30, 1 << 30, 1 << 30, 1 << 30);
        var received = await ((MemoryObjectStore)repository.Objects).ReceiveAsync(PipeReader.Create(new MemoryStream(pack)), limits, Cancellation);
        ((MemoryObjectStore)repository.Objects).Add(received, received.Entries.Keys, new HashSet<ObjectId>());
        return (repository, commit);
    }
}
