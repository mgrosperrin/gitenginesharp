using System.Globalization;
using System.Text;
using GitEngineSharp.Core.Tests.Packs;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Objects;

public class GitTreeBuilderTests
{
    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Tree_of_10000_files_has_the_same_id_as_with_git(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        var builder = new GitTreeBuilder(algorithm);
        var input = new StringBuilder();
        for (var i = 0; i < 10_000; i++)
        {
            // Names that sort differently depending on whether they are files or directories.
            var path = $"d{i % 7}/{(i % 3 == 0 ? $"s{i % 11}/t{i % 13}" : $"s{i % 11}.x")}/f{i}{(i % 2 == 0 ? "" : ".txt")}";
            var content = Encoding.UTF8.GetBytes($"content {i % 5000}\n");
            input.Append(CultureInfo.InvariantCulture, $"blob\nmark :{i + 1}\ndata {content.Length}\ncontent {i % 5000}\n\n");
            builder.AddFile(path, content);
        }

        input.Append("commit refs/heads/main\ncommitter C <c@x> 1 +0000\ndata 1\nm\n");
        for (var i = 0; i < 10_000; i++)
        {
            var path = $"d{i % 7}/{(i % 3 == 0 ? $"s{i % 11}/t{i % 13}" : $"s{i % 11}.x")}/f{i}{(i % 2 == 0 ? "" : ".txt")}";
            input.Append(CultureInfo.InvariantCulture, $"M 100644 :{i + 1} {path}\n");
        }

        var tree = builder.Build();
        repository.GitWithInput(Encoding.UTF8.GetBytes(input.ToString()), "fast-import", "--quiet");

        Assert.Equal(repository.Git("rev-parse", "main^{tree}"), tree.Id.ToString());

        // In a new repository, the objects are enough to read everything, and none is superfluous.
        using var target = new TestRepository(algorithm);
        target.Run(await PackWriterTests.WriteAsync([.. tree.Objects], algorithm), "index-pack", "--strict", "--stdin");
        Assert.Equal(10_000, target.Git("ls-tree", "-r", "--name-only", $"{tree.Id}").Split('\n').Length);
        Assert.Equal(
            tree.ObjectCount,
            target.Git("rev-list", "--objects", "--no-object-names", $"{tree.Id}").Split('\n').Distinct().Count());
        Assert.Equal(
            tree.ObjectCount, target.Git("cat-file", "--batch-all-objects", "--batch-check").Split('\n').Length);
    }

    [Fact]
    public void Identical_contents_are_kept_once()
    {
        var builder = new GitTreeBuilder();
        builder.AddFile("a/x", "same"u8.ToArray());
        builder.AddFile("b/x", "same"u8.ToArray());

        // One blob, one tree for "a" and "b", and the root.
        Assert.Equal(3, builder.Build().ObjectCount);
    }

    [Fact]
    public void Empty_tree_is_the_one_of_git() =>
        Assert.Equal("4b825dc642cb6eb9a060e54bf8d69288fbee4904", new GitTreeBuilder().Build().Id.ToString());

    [Fact]
    public void Builder_can_be_completed_after_a_build()
    {
        var builder = new GitTreeBuilder();
        builder.AddFile("a/x", "1"u8.ToArray());
        var first = builder.Build();
        builder.AddFile("a/y", "2"u8.ToArray());
        var second = builder.Build();

        var direct = new GitTreeBuilder();
        direct.AddFile("a/y", "2"u8.ToArray());
        direct.AddFile("a/x", "1"u8.ToArray());

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(direct.Build().Id, second.Id);
        Assert.Equal(3, first.ObjectCount);
    }

    [Fact]
    public async Task Streams_give_the_same_tree_as_memory()
    {
        var content = new byte[200_000];
        new Random(1).NextBytes(content);
        var fromMemory = new GitTreeBuilder();
        fromMemory.AddFile("a", content, GitFileMode.Executable);
        var fromStream = new GitTreeBuilder();
        await fromStream.AddFileAsync(
            "a", content.Length, _ => ValueTask.FromResult<Stream>(new MemoryStream(content)), GitFileMode.Executable, TestContext.Current.CancellationToken);

        Assert.Equal(fromMemory.Build().Id, fromStream.Build().Id);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(0)]
    public async Task Stream_of_another_length_is_refused(int length)
    {
        var builder = new GitTreeBuilder();

        await Assert.ThrowsAsync<IOException>(async () => await builder.AddFileAsync(
            "a", length, _ => ValueTask.FromResult<Stream>(new MemoryStream(new byte[10])), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(builder.Build().Root.Entries);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/a")]
    [InlineData("a/")]
    [InlineData("a//b")]
    [InlineData("../a")]
    [InlineData("a/../b")]
    [InlineData("./a")]
    [InlineData(".git/config")]
    [InlineData("a/.GIT/config")]
    [InlineData("git~1/config")]
    [InlineData(".git::$INDEX_ALLOCATION/config")]
    [InlineData(".g\u200cit/config")]
    [InlineData("a\0b")]
    [InlineData(".gitmodules/x")]
    [InlineData("a/.gitattributes/x")]
    public void Dangerous_paths_are_refused(string path)
    {
        var builder = new GitTreeBuilder();

        Assert.Throws<ArgumentException>(() => builder.AddFile(path, default));
        Assert.Throws<ArgumentException>(() => builder.AddExisting(path, GitFileMode.File, GitBlob.Create(default).Id));

        var tree = builder.Build();
        Assert.Empty(tree.Root.Entries);
        Assert.Equal(1, tree.ObjectCount);
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("a", "a/b")]
    [InlineData("a/b", "a")]
    [InlineData("a/b", "a/b/c/d")]
    [InlineData("a/b/c/d", "a/b")]
    public void Conflicting_paths_are_refused(string first, string second)
    {
        var builder = new GitTreeBuilder();
        builder.AddFile(first, "1"u8.ToArray());
        var expected = builder.Build();

        Assert.Throws<ArgumentException>(() => builder.AddFile(second, "2"u8.ToArray()));

        Assert.Equal(expected.Id, builder.Build().Id);
        Assert.Equal(expected.ObjectCount, builder.Build().ObjectCount);
    }

    [Fact]
    public async Task Path_taken_while_a_content_is_read_is_refused()
    {
        var builder = new GitTreeBuilder();

        await Assert.ThrowsAsync<ArgumentException>(async () => await builder.AddFileAsync(
            "a/b",
            0,
            _ =>
            {
                builder.AddFile("a", default);
                return ValueTask.FromResult(Stream.Null);
            },
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Single(builder.Build().Root.Entries);
    }

    [Fact]
    public async Task Files_can_be_added_concurrently()
    {
        var concurrent = new GitTreeBuilder();
        var sequential = new GitTreeBuilder();
        await Task.WhenAll(Enumerable.Range(0, 1000).Select(async i =>
        {
            await Task.Yield();
            await concurrent.AddFileAsync(
                $"d{i % 10}/f{i}",
                1,
                async _ =>
                {
                    await Task.Yield();
                    return new MemoryStream([(byte)i]);
                },
                cancellationToken: TestContext.Current.CancellationToken);
        }));
        for (var i = 0; i < 1000; i++)
        {
            sequential.AddFile($"d{i % 10}/f{i}", new[] { (byte)i });
        }

        Assert.Equal(sequential.Build().Id, concurrent.Build().Id);
        Assert.Equal(sequential.Build().ObjectCount, concurrent.Build().ObjectCount);
    }

    [Fact]
    public void Depth_is_limited_as_in_git()
    {
        var builder = new GitTreeBuilder();
        var deepest = string.Join('/', Enumerable.Repeat("a", 2048));

        builder.AddFile(deepest, default);
        Assert.Throws<ArgumentException>(() => builder.AddFile("b/" + deepest, default));

        Assert.Equal(2048 + 1, builder.Build().ObjectCount);
    }

    [Fact]
    public void Existing_objects_are_referenced_but_not_sent()
    {
        var id = GitBlob.Create("elsewhere"u8.ToArray()).Id;
        var builder = new GitTreeBuilder();
        builder.AddExisting("a", GitFileMode.File, id);
        builder.AddExisting("lib/sub", GitFileMode.Submodule, id);
        builder.AddExisting("dir", GitFileMode.Directory, id);

        var tree = builder.Build();

        Assert.Equal(2, tree.ObjectCount);
        Assert.Throws<ArgumentException>(() => builder.AddFile("dir/x", default));
        Assert.Throws<ArgumentException>(() => builder.AddExisting("b", GitFileMode.File, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.AddExisting("b", GitFileMode.None, id));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.AddFile("b", default, GitFileMode.Directory));
    }

    [Fact]
    public void Path_and_builder_do_not_share_their_memory()
    {
        var bytes = "a/b"u8.ToArray();
        var builder = new GitTreeBuilder();
        builder.AddFile(new GitPath(bytes), default);
        var expected = builder.Build().Id;

        "../"u8.CopyTo(bytes);

        Assert.Equal(expected, builder.Build().Id);
    }
}
