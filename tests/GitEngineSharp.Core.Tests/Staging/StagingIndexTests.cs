using System.Globalization;
using System.Text;
using GitEngineSharp.Objects;
using GitEngineSharp.Staging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Staging;

public sealed class StagingIndexTests
{
    private static readonly string[] Names = ["a", "a-", "b", "a.b", "é"];

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1, 2)]
    [InlineData(GitHashAlgorithm.Sha256, 4)]
    public async Task Random_edits_give_the_same_index_as_Git(GitHashAlgorithm algorithm, int version)
    {
        using var git = new TestRepository(algorithm);
        git.Git("config", "index.version", version.ToString(CultureInfo.InvariantCulture));
        var ids = Enumerable.Range(0, 4)
            .Select(i => ObjectId.Parse(git.GitWithInput([(byte)i], "hash-object", "-w", "--stdin")))
            .ToArray();
        git.GitWithInput(Encoding.UTF8.GetBytes($"100644 {ids[0]}\tstart\n"), "update-index", "--index-info");
        var index = git.OpenIndex(algorithm).Read(IndexSample.Token);
        var store = git.OpenObjects(algorithm);
        var random = new Random(version);
        for (var round = 0; round < 100; round++)
        {
            var lines = new StringBuilder();
            for (var i = random.Next(1, 8); i > 0; i--)
            {
                var path = string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => Names[random.Next(Names.Length)]));
                var id = ids[random.Next(ids.Length)];
                var stage = random.Next(6) == 0 ? random.Next(1, 4) : 0;
                if (random.Next(4) == 0 || (stage != 0 && index.Find(path) is not null))
                {
                    if (index.Remove(path))
                    {
                        lines.Append(CultureInfo.InvariantCulture, $"0 {id}\t{path}\n");
                    }
                }
                else if (!HasDefectInGit(path, stage))
                {
                    var mode = random.Next(3) switch { 0 => GitFileMode.File, 1 => GitFileMode.Executable, _ => GitFileMode.SymbolicLink };
                    index.Add(new IndexEntry(path, mode, id) { Stage = stage });
                    lines.Append(CultureInfo.InvariantCulture, $"{Convert.ToString((int)mode, 8)} {id} {stage}\t{path}\n");
                }
            }

            git.GitWithInput(Encoding.UTF8.GetBytes(lines.ToString()), "update-index", "--add", "--replace", "--index-info");
            CheckSame();

            // Conflicts prevent writing a tree.
            var hasConflict = index.Entries.ToArray().Any(e => e.Stage != 0);
            var (exitCode, output) = git.TryRun("write-tree");
            Assert.Equal(hasConflict, exitCode != 0);
            if (hasConflict)
            {
                Assert.Throws<GitException>(() => index.WriteTrees(store.Contains, IndexSample.Token));
                continue;
            }

            var trees = index.WriteTrees(store.Contains, IndexSample.Token);
            Assert.Equal(output.TrimEnd('\n'), trees.Id.ToString());
            foreach (var tree in trees.Trees)
            {
                await store.WriteAsync(ObjectSource.FromObject(tree), IndexSample.Token);
            }

            CheckSame();
        }

        void CheckSame() => Assert.Equal(File.ReadAllBytes(git.GetIndexPath()), IndexSample.Write(index));

        // Git 2.43 can keep a file and a directory of the same name if the file is the last entry, or if the stages are different.
        bool HasDefectInGit(string path, int stage)
        {
            var entries = index.Entries.ToArray();
            return entries is [.., var last] && $"{path}/".StartsWith($"{last.Path}/", StringComparison.Ordinal) && last.Path != path
                || entries.Any(e => e.Stage != stage && e.Path != path
                    && ($"{e.Path}/".StartsWith($"{path}/", StringComparison.Ordinal) || $"{path}/".StartsWith($"{e.Path}/", StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Written_trees_and_index_are_those_of_Git(GitHashAlgorithm algorithm)
    {
        using var git = new TestRepository(algorithm);
        var store = git.OpenObjects(algorithm);
        var file = git.OpenIndex(algorithm);
        ObjectId treeId;
        using (var locked = file.Lock(IndexSample.Token))
        {
            foreach (var path in new[] { "z", "a/b/c", "a/b.c", "a.b", "a/d" })
            {
                git.WriteFile(path, path);
                var blob = GitBlob.Create(Encoding.UTF8.GetBytes(path), algorithm);
                await store.WriteAsync(ObjectSource.FromObject(blob), IndexSample.Token);
                locked.Index.Add(new IndexEntry(path, GitFileMode.File, blob.Id)
                {
                    Stamp = FileState.Read(Path.Join(git.Path, path))!.Value.Stamp,
                });
            }

            var trees = locked.Index.WriteTrees(store.Contains, IndexSample.Token);
            foreach (var tree in trees.Trees)
            {
                await store.WriteAsync(ObjectSource.FromObject(tree), IndexSample.Token);
            }

            treeId = trees.Id;
            locked.Commit(IndexSample.Token);
        }

        Assert.Equal(5, git.Git("ls-files", "--stage", "--debug").Split('\n').Count(line => line.Contains("size:", StringComparison.Ordinal)));
        Assert.Equal("", git.Git("fsck", "--strict", "--no-dangling"));
        Assert.Equal(treeId.ToString(), git.Git("write-tree"));
        git.Git("commit", "-q", "-m", "1");

        // Nothing is created again.
        var index = file.Read(IndexSample.Token);
        Assert.Empty(index.WriteTrees(store.Contains, IndexSample.Token).Trees);
        Assert.False(index.IsChanged);
        index.Add(index.Find("a/d")! with { Mode = GitFileMode.Executable });
        Assert.Equal(2, index.WriteTrees(store.Contains, IndexSample.Token).Trees.Count);
        Assert.Equal("", git.Git("status", "--porcelain"));
    }

    [Fact]
    public void Paths_without_content_are_not_in_the_trees()
    {
        using var git = new TestRepository();
        foreach (var path in new[] { "d/x", "e/y", "f/1", "f/2" })
        {
            git.WriteFile(path, "");
        }

        git.Git("add", "e", "f/1");
        git.Git("add", "-N", ".");
        var index = git.OpenIndex().Read(IndexSample.Token);
        var trees = index.WriteTrees(git.OpenObjects().Contains, IndexSample.Token);
        Assert.Equal(git.Git("write-tree"), trees.Id.ToString());
        Assert.Equal(File.ReadAllBytes(git.GetIndexPath()), IndexSample.Write(index));
    }

    [Fact]
    public void Trees_with_a_missing_object_are_refused()
    {
        using var git = new TestRepository();
        var index = IndexFormatTests.Create(
            new IndexEntry("a", GitFileMode.File, ObjectId.Parse("e69de29bb2d1d6434b8b29ae775ad8c2e48c5392")));
        Assert.Throws<GitObjectNotFoundException>(() => index.WriteTrees(git.OpenObjects().Contains, IndexSample.Token));
    }

    [Fact]
    public void Index_of_a_tree_is_that_of_Git()
    {
        using var git = new TestRepository();
        foreach (var path in new[] { "a/b/c", "a/b.c", "a.b", "a/d", "z/1", "zz" })
        {
            git.WriteFile(path, path);
        }

        git.Git("add", ".");
        var tree = git.Git("write-tree");
        git.Git("read-tree", tree);
        var index = IndexTreeReader.Read(ReadTree(git, ObjectId.Parse(tree)), (id, _) => ReadTree(git, id), IndexSample.Token);
        Assert.Equal(File.ReadAllBytes(git.GetIndexPath()), IndexSample.Write(index));
    }

    [Fact]
    public void Hostile_trees_are_refused()
    {
        var blob = GitBlob.Create(Array.Empty<byte>());
        var trees = new Dictionary<ObjectId, GitTree>();

        CheckRefused(Add([("..", "100644", blob.Id)]));
        CheckRefused(Add([("b", "100644", blob.Id), ("a", "100644", blob.Id)]));
        CheckRefused(Add([("a", "100644", blob.Id), ("a", "40000", Add([("b", "100644", blob.Id)]).Id)]));
        CheckRefused(Add([(".git", "40000", Add([]).Id)]));

        // Each tree contains the previous one several times: a few small objects describe an endless list.
        var tree = Add([]);
        for (var i = 0; i < 30; i++)
        {
            tree = Add([.. Enumerable.Range(0, 20).Select(j => ($"{(char)('a' + j)}", "40000", tree.Id))]);
        }

        CheckRefused(tree);

        for (var i = 0; i < 3000; i++)
        {
            tree = Add([("a", "40000", i == 0 ? Add([]).Id : tree.Id)]);
        }

        CheckRefused(tree);

        void CheckRefused(GitTree root) =>
            Assert.Throws<GitInvalidDataException>(() => IndexTreeReader.Read(root, (id, _) => trees[id], IndexSample.Token, maxMemory: 20_000_000));

        GitTree Add((string Name, string Mode, ObjectId Id)[] entries)
        {
            var content = entries.SelectMany(e => (byte[])[.. Encoding.ASCII.GetBytes($"{e.Mode} {e.Name}\0"), .. Convert.FromHexString(e.Id.ToString())]);
            var result = GitTree.Parse(content.ToArray());
            trees[result.Id] = result;
            return result;
        }
    }

    [Fact]
    public void Deep_paths_need_no_recursion()
    {
        var id = GitBlob.Create(Array.Empty<byte>()).Id;
        var index = new StagingIndex(GitHashAlgorithm.Sha1);
        index.Add(new IndexEntry(string.Join('/', Enumerable.Repeat("a", 2048)), GitFileMode.File, id));
        Assert.Throws<ArgumentException>(() => index.Add(new IndexEntry(string.Join('/', Enumerable.Repeat("b", 2049)), GitFileMode.File, id)));
        Exception? error = null;
        var thread = new Thread(Run, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);

        void Run()
        {
            try
            {
                Assert.Equal(2048, index.WriteTrees(_ => true, CancellationToken.None).Trees.Count);
                using var stream = new MemoryStream();
                IndexWriter.Write(stream, index, 2, skipsHash: false, CancellationToken.None);
                var read = IndexReader.Read(stream.ToArray(), GitHashAlgorithm.Sha1, DateTime.UnixEpoch, CancellationToken.None);
                Assert.Empty(read.WriteTrees(_ => true, CancellationToken.None).Trees);
            }
            catch (Exception e)
            {
                error = e;
            }
        }
    }

    [Fact]
    public void Entries_are_found_by_directory()
    {
        var id = GitBlob.Create(Array.Empty<byte>()).Id;
        var index = new StagingIndex(GitHashAlgorithm.Sha1);
        foreach (var path in new[] { "a/2", "a-", "a/b/1", "a0", "b", "a/1" })
        {
            index.Add(new IndexEntry(path, GitFileMode.File, id));
        }

        Assert.Equal(["a/1", "a/2", "a/b/1"], GetPaths("a"));
        Assert.Equal(["a/b/1"], GetPaths("a/b"));
        Assert.Empty(GetPaths("b"));
        Assert.Empty(GetPaths("c"));
        Assert.Equal(6, GetPaths("").Length);

        string[] GetPaths(string directory) => [.. index.GetEntries(directory).ToArray().Select(e => e.Path.ToString())];
    }

    private static GitTree ReadTree(TestRepository git, ObjectId id) => GitTree.Parse(git.Run([], "cat-file", "tree", id.ToString()));
}
