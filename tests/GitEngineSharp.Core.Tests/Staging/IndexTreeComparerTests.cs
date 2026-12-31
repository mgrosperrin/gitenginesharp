using GitEngineSharp.Staging;

namespace GitEngineSharp.Core.Tests.Staging;

public sealed class IndexTreeComparerTests
{
    private readonly Dictionary<ObjectId, GitTree> _trees = [];
    private readonly GitBlob _blob = GitBlob.Create(new byte[] { 1 });
    private int _readCount;

    [Fact]
    public void Known_directories_are_not_read()
    {
        var directory = Add(new GitTreeEntry("file", GitFileMode.File, _blob.Id));
        var root = Add(new GitTreeEntry("a", GitFileMode.Directory, directory), new GitTreeEntry("b", GitFileMode.Directory, directory));
        var index = IndexTreeReader.Read(_trees[root], Read, IndexSample.Token);
        Assert.Empty(Compare(root, index));
        _readCount = 0;
        Assert.Empty(Compare(root, index));
        Assert.Equal(0, _readCount);

        index.Add(new IndexEntry("a/new", GitFileMode.File, _blob.Id));
        var difference = Assert.Single(Compare(root, index));
        Assert.Equal(("a/new", null), (difference.Path.ToString(), difference.Tree));

        // The root and "a", but not "b".
        Assert.Equal(2, _readCount);
        Assert.Equal(3, Compare(null, index).Count);
    }

    [Fact]
    public void File_and_directory_of_the_same_name_are_different()
    {
        var directory = Add(new GitTreeEntry("file", GitFileMode.File, _blob.Id));
        var root = Add(
            new GitTreeEntry("a", GitFileMode.Directory, directory), new GitTreeEntry("a.b", GitFileMode.File, _blob.Id), new GitTreeEntry("c", GitFileMode.File, _blob.Id));
        var index = new StagingIndex(GitHashAlgorithm.Sha1);
        foreach (var path in new[] { "a", "a.b", "c/file", "c/other" })
        {
            index.Add(new IndexEntry(path, GitFileMode.File, _blob.Id));
        }

        Assert.Equal(
            ["a:False:True", "a/file:True:False", "c:True:False", "c/file:False:True", "c/other:False:True"],
            Compare(root, index).Select(d => $"{d.Path}:{d.Tree is not null}:{d.Index is not null}"));
    }

    [Fact]
    public void Endless_trees_are_refused()
    {
        var id = Add(new GitTreeEntry("file", GitFileMode.File, _blob.Id));
        for (var i = 0; i < 60; i++)
        {
            id = Add(new GitTreeEntry("a", GitFileMode.Directory, id), new GitTreeEntry("b", GitFileMode.Directory, id));
        }

        var index = new StagingIndex(GitHashAlgorithm.Sha1);
        Assert.Throws<GitInvalidDataException>(() => IndexTreeComparer.Compare(id, index, Read, IndexSample.Token, maxEntries: 10_000));

        for (var i = 0; i < 2100; i++)
        {
            id = Add(new GitTreeEntry("a", GitFileMode.Directory, id));
        }

        Assert.Throws<GitInvalidDataException>(() => Compare(id, index));
    }

    [Fact]
    public void Tree_that_is_not_sorted_is_refused()
    {
        byte[] a = [.. "100644 a\0"u8, .. new byte[20]];
        byte[] b = [.. "100644 b\0"u8, .. new byte[20]];
        foreach (var content in new byte[][] { [.. b, .. a], [.. a, .. a] })
        {
            var tree = GitTree.Parse(content);
            _trees[tree.Id] = tree;
            Assert.Throws<GitInvalidDataException>(() => Compare(tree.Id, new StagingIndex(GitHashAlgorithm.Sha1)));
        }
    }

    private List<IndexTreeDifference> Compare(ObjectId? tree, StagingIndex index) => IndexTreeComparer.Compare(tree, index, Read, IndexSample.Token);

    private GitTree Read(ObjectId id, CancellationToken cancellationToken)
    {
        _readCount++;
        return _trees[id];
    }

    private ObjectId Add(params GitTreeEntry[] entries)
    {
        var tree = GitTree.Create(entries);
        _trees[tree.Id] = tree;
        return tree.Id;
    }
}
