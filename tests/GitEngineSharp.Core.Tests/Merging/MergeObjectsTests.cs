using System.Text;
using GitEngineSharp.Merging;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Core.Tests.Merging;

public class MergeObjectsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Objects_that_are_no_longer_used_are_forgotten()
    {
        using var store = new MemoryObjectStore(GitHashAlgorithm.Sha1);
        using var objects = new MergeObjects(store, minForgottenLength: 10);
        var (file, forgotten) = (Create("used file"), Create("old file"));
        var directory = GitTree.Create([new GitTreeEntry(new GitPath("f"), GitFileMode.File, file.Id)]);
        var root = GitTree.Create([new GitTreeEntry(new GitPath("d"), GitFileMode.Directory, directory.Id)]);
        var someone = new GitIdentity("A", "a", DateTimeOffset.UnixEpoch);
        var commit = GitCommit.Create(root.Id, [], someone, someone, "m");
        GitObject[] used = [file, directory, root, commit];
        foreach (var value in used.Append(forgotten))
        {
            objects.Add(value);
        }

        objects.ForgetExcept([root.Id], Token);

        Assert.Equal(used, used.Select(o => objects.FindCreated(o.Id)));
        Assert.Null(objects.FindCreated(forgotten.Id));
    }

    [Fact]
    public void Nothing_is_forgotten_as_long_as_it_is_small()
    {
        using var store = new MemoryObjectStore(GitHashAlgorithm.Sha1);
        using var objects = new MergeObjects(store);
        var file = Create("file");
        objects.Add(file);

        objects.ForgetExcept([], Token);

        Assert.Same(file, objects.FindCreated(file.Id));
    }

    [Fact]
    public void The_total_size_is_limited()
    {
        using var store = new MemoryObjectStore(GitHashAlgorithm.Sha1);
        using var objects = new MergeObjects(store, maxLength: 10);
        objects.Add(Create("12345678"));
        objects.Add(Create("12345678"));

        Assert.Throws<GitException>(() => objects.Add(Create("other")));
    }

    private static GitBlob Create(string text) => GitBlob.Create(Encoding.UTF8.GetBytes(text));
}
