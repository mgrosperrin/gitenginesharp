using System.Buffers;
using System.Text;
using GitEngineSharp.Client.Tests.Http;
using GitEngineSharp.Protocol;
using GitEngineSharp.Tests;
using Microsoft.AspNetCore.Http;

namespace GitEngineSharp.Client.Tests;

public class GitRemoteTests
{
    private const string Secret = "s3cr3t-token";
    private const string Null = "0000000000000000000000000000000000000000";

    private static readonly GitIdentity Identity = new("A", "a@x", DateTimeOffset.UnixEpoch);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Successive_versions_are_published(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);

        // An empty repository, then a second version, then another branch.
        var empty = await remote.GetBranchAsync("main", Cancellation);
        Assert.Null(empty.CommitId);
        Assert.Equal(algorithm, empty.HashAlgorithm);
        var (first, firstTree) = CreateVersion("1", empty);
        var result = await remote.PushAsync(first, firstTree, empty, Cancellation);
        Assert.Equal((GitPushStatus.Updated, first.Id, null), (result.Status, result.TargetId, result.Reason));

        var main = await remote.GetBranchAsync("main", Cancellation);
        Assert.Equal(first.Id, main.CommitId);
        var (second, secondTree) = CreateVersion("2", main);
        Assert.Equal(GitPushStatus.Updated, (await remote.PushAsync(second, secondTree, main, Cancellation)).Status);
        var other = await remote.GetBranchAsync("features/\u00e9", Cancellation);
        Assert.Equal(GitPushStatus.Updated, (await remote.PushAsync(second, secondTree, other, Cancellation)).Status);

        Assert.Equal($"{second.Id}\n{first.Id}", repository.Git("rev-list", "main"));
        Assert.Equal(second.Id.ToString(), repository.Git("rev-parse", "features/\u00e9"));
        Assert.Equal("2", repository.Git("show", "main:file"));
        repository.Git("fsck", "--strict", "--full");

        // The same call again, as after an unknown outcome.
        Assert.Equal(GitPushStatus.AlreadyUpToDate, (await remote.PushAsync(second, secondTree, main, Cancellation)).Status);
    }

    [Fact]
    public async Task Branch_is_replaced_only_if_it_has_not_moved()
    {
        using var repository = new TestRepository();
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var main = await remote.GetBranchAsync("main", Cancellation);
        var (first, tree) = CreateVersion("1", main);
        Assert.Equal(GitPushStatus.Updated, (await remote.ForcePushAsync(first, tree, main, Cancellation)).Status);
        var before = await remote.GetBranchAsync("main", Cancellation);
        var (second, secondTree) = CreateVersion("2", before);
        await remote.PushAsync(second, secondTree, before, Cancellation);

        // Someone else has pushed the second commit: the first state is no longer valid.
        var (rewritten, rewrittenTree) = CreateVersion("3", main);
        var moved = await remote.ForcePushAsync(rewritten, rewrittenTree, before, Cancellation);
        Assert.Equal((GitPushStatus.ReferenceMoved, second.Id), (moved.Status, moved.TargetId));
        moved = await remote.ForcePushAsync(first.Id, main, Cancellation);
        Assert.Equal((GitPushStatus.ReferenceMoved, second.Id), (moved.Status, moved.TargetId));
        Assert.Equal($"{second.Id}", repository.Git("rev-parse", "main"));

        // With the right state, the history is replaced, but not with a normal push.
        var current = await remote.GetBranchAsync("main", Cancellation);
        await Assert.ThrowsAsync<ArgumentException>(() => remote.PushAsync(rewritten, rewrittenTree, current, Cancellation));
        Assert.Equal(GitPushStatus.Updated, (await remote.ForcePushAsync(rewritten, rewrittenTree, current, Cancellation)).Status);
        Assert.Equal($"{rewritten.Id}", repository.Git("rev-list", "main"));

        // A commit that the server has does not need to be sent, and one that it lacks is refused.
        current = await remote.GetBranchAsync("main", Cancellation);
        Assert.Equal(GitPushStatus.Updated, (await remote.ForcePushAsync(second.Id, current, Cancellation)).Status);
        Assert.Equal($"{second.Id}\n{first.Id}", repository.Git("rev-list", "main"));
        current = await remote.GetBranchAsync("main", Cancellation);
        var missing = ObjectId.Parse(new string('1', 40));
        Assert.Equal(GitPushStatus.Rejected, (await remote.ForcePushAsync(missing, current, Cancellation)).Status);
        await Assert.ThrowsAsync<ArgumentException>(() => remote.ForcePushAsync(default(ObjectId), current, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => remote.ForcePushAsync(rewritten, secondTree, current, Cancellation));

        // The server can refuse to replace a history.
        repository.Git("config", "receive.denyNonFastForwards", "true");
        var refused = await remote.ForcePushAsync(rewritten, rewrittenTree, current, Cancellation);
        Assert.Equal((GitPushStatus.Rejected, "non-fast-forward"), (refused.Status, refused.Reason));
        Assert.Equal($"{second.Id}", repository.Git("rev-parse", "main"));
    }

    [Fact]
    public async Task Only_what_changed_in_a_commit_is_sent()
    {
        using var repository = new TestRepository();
        long received = 0;
        var serve = GitHttpBackend.Serve(repository);
        await using var server = await TestServer.StartAsync(async context =>
        {
            received += context.Request.ContentLength ?? 0;
            await serve(context);
        });
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var main = await remote.GetBranchAsync("main", Cancellation);
        var files = new GitTreeBuilder();
        var big = new byte[200_000];
        new Random(1).NextBytes(big);
        files.AddFile("assets/big", big);
        files.AddFile("source/a", "1"u8.ToArray());
        var tree = files.Build();
        await remote.PushAsync(GitCommit.Create(tree.Id, [], Identity, Identity, "m"), tree, main, Cancellation);

        using var clone = await remote.CloneAsync(new GitFetchOptions { Depth = 1 }, Cancellation);
        main = await remote.GetBranchAsync("main", Cancellation);
        var edit = GitTreeBuilder.FromCommit(clone, main.CommitId!.Value, cancellationToken: Cancellation);
        edit.SetFile("source/a", "2"u8.ToArray());
        tree = edit.Build();
        received = 0;
        var result = await remote.PushAsync(GitCommit.Create(tree.Id, [main.CommitId.Value], Identity, Identity, "m"), tree, main, Cancellation);

        Assert.Equal(GitPushStatus.Updated, result.Status);
        Assert.Equal(3, tree.ObjectCount);
        Assert.InRange(received, 0, 2_000);
        Assert.Equal("2", repository.Git("show", "main:source/a"));
        Assert.Equal("assets/big\nsource/a", repository.Git("ls-tree", "-r", "--name-only", "main"));
        repository.Git("fsck", "--strict", "--full");
    }

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Tags_are_created_read_and_deleted(GitHashAlgorithm algorithm)
    {
        using var repository = new TestRepository(algorithm);
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var main = await remote.GetBranchAsync("main", Cancellation);
        var (commit, tree) = CreateVersion("1", main);
        await remote.PushAsync(commit, tree, main, Cancellation);

        var annotated = GitTag.Create("v1.0", commit.Id, Identity, "Version 1");
        var nested = GitTag.Create("nested", annotated.Id, Identity, "m", GitObjectType.Tag);
        foreach (var result in new[]
        {
            await remote.PushTagAsync(annotated, Cancellation), await remote.PushTagAsync("light", commit.Id, Cancellation),
            await remote.PushTagAsync(nested, Cancellation), await remote.PushTagAsync("file", tree.Root.Entries[0].Id, Cancellation),
        })
        {
            Assert.Equal((GitPushStatus.Updated, null), (result.Status, result.Reason));
        }

        Assert.Equal("Version 1", repository.Git("tag", "-l", "--format=%(contents)", "v1.0"));
        repository.Git("fsck", "--strict", "--full");

        // The same tag again changes nothing, and another value is refused.
        Assert.Equal(GitPushStatus.AlreadyUpToDate, (await remote.PushTagAsync(annotated, Cancellation)).Status);
        var moved = await remote.PushTagAsync("v1.0", commit.Id, Cancellation);
        Assert.Equal((GitPushStatus.ReferenceMoved, annotated.Id), (moved.Status, moved.TargetId));
        Assert.Contains("already exists", moved.Reason, StringComparison.Ordinal);

        using var clone = await remote.CloneAsync(cancellationToken: Cancellation);
        var target = clone.FindReference("refs/tags/v1.0")!.TargetId!.Value;
        Assert.Equal("Version 1\n", clone.ReadTag(target, Cancellation).Message);
        foreach (var name in new[] { "v1.0", "light", "nested" })
        {
            Assert.Equal(commit.Id, clone.FindCommit(clone.FindReference($"refs/tags/{name}")!.TargetId!.Value, Cancellation)!.Id);
        }

        Assert.Null(clone.FindCommit(clone.FindReference("refs/tags/file")!.TargetId!.Value, Cancellation));

        Assert.Equal(GitPushStatus.ReferenceMoved, (await remote.DeleteTagAsync("v1.0", commit.Id, Cancellation)).Status);
        var deleted = await remote.DeleteTagAsync("v1.0", annotated.Id, Cancellation);
        Assert.Equal((GitPushStatus.Updated, null, null), (deleted.Status, deleted.TargetId, deleted.Reason));
        Assert.Equal(GitPushStatus.AlreadyUpToDate, (await remote.DeleteTagAsync("v1.0", annotated.Id, Cancellation)).Status);
        Assert.Equal("file\nlight\nnested", repository.Git("tag"));
    }

    [Fact]
    public async Task Names_that_Git_does_not_create_can_be_read_and_deleted()
    {
        using var repository = new TestRepository();
        var id = ObjectId.Parse(repository.Git("commit-tree", "-m", "x", repository.GitWithInput(default, "mktree")));
        repository.Git("update-ref", "refs/tags/-old", id.ToString());
        repository.Git("update-ref", "refs/heads/-old", id.ToString());
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);

        var branch = await remote.GetBranchAsync("-old", Cancellation);
        Assert.Equal(id, branch.CommitId);
        var (commit, tree) = CreateVersion("1", branch);
        Assert.Equal(GitPushStatus.Updated, (await remote.PushAsync(commit, tree, branch, Cancellation)).Status);
        Assert.Equal(GitPushStatus.Updated, (await remote.DeleteTagAsync("-old", id, Cancellation)).Status);

        var created = await remote.GetBranchAsync("-new", Cancellation);
        (commit, tree) = CreateVersion("1", created);
        await Assert.ThrowsAsync<ArgumentException>(() => remote.PushAsync(commit, tree, created, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => remote.PushTagAsync("HEAD", id, Cancellation));
        Assert.Equal("refs/heads/-old", repository.Git("for-each-ref", "--format=%(refname)"));
    }

    [Fact]
    public async Task Tag_of_an_object_that_the_server_lacks_is_refused()
    {
        using var repository = new TestRepository();
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var missing = ObjectId.Parse(new string('1', 40));

        Assert.Equal(GitPushStatus.Rejected, (await remote.PushTagAsync("light", missing, Cancellation)).Status);
        var tag = GitTag.Create("annotated", missing, Identity, "m");
        Assert.Equal(GitPushStatus.Rejected, (await remote.PushTagAsync(tag, Cancellation)).Status);
        await Assert.ThrowsAsync<GitException>(() => remote.PushTagAsync("other", ObjectId.Parse(new string('1', 64)), Cancellation));
        Assert.Equal("", repository.Git("tag"));
    }

    [Fact]
    public async Task Branch_that_moved_is_not_overwritten()
    {
        using var repository = new TestRepository();
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var before = await remote.GetBranchAsync("main", Cancellation);
        var (mine, mineTree) = CreateVersion("mine", before);
        var (theirs, theirsTree) = CreateVersion("theirs", before);
        await remote.PushAsync(theirs, theirsTree, before, Cancellation);

        var result = await remote.PushAsync(mine, mineTree, before, Cancellation);

        Assert.Equal(GitPushStatus.ReferenceMoved, result.Status);
        Assert.Equal(theirs.Id, result.TargetId);
        Assert.NotNull(result.Reason);
        Assert.Equal(theirs.Id.ToString(), repository.Git("rev-parse", "main"));
    }

    [Fact]
    public async Task Simultaneous_pushes_are_told_apart_from_a_refusal()
    {
        using var repository = new TestRepository();
        var official = GitHttpBackend.Serve(repository);
        Func<Task>? beforePush = null;
        await using var server = await TestServer.StartAsync(async context =>
        {
            if (context.Request.Method == "POST" && Interlocked.Exchange(ref beforePush, null) is { } action)
            {
                await action();
            }

            await official(context);
        });
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var before = await remote.GetBranchAsync("main", Cancellation);
        var (mine, mineTree) = CreateVersion("mine", before);
        var (theirs, theirsTree) = CreateVersion("theirs", before);

        // Someone else pushes after the branch was checked, but before the server receives this push.
        beforePush = () => remote.PushAsync(theirs, theirsTree, before, Cancellation);
        var moved = await remote.PushAsync(mine, mineTree, before, Cancellation);
        var other = await remote.GetBranchAsync("other", Cancellation);
        beforePush = () => remote.PushAsync(mine, mineTree, other, Cancellation);
        var same = await remote.PushAsync(mine, mineTree, other, Cancellation);

        Assert.Equal((GitPushStatus.ReferenceMoved, theirs.Id), (moved.Status, moved.TargetId));
        Assert.Contains("The server says: ", moved.Reason, StringComparison.Ordinal);
        Assert.Equal((GitPushStatus.AlreadyUpToDate, mine.Id, null), (same.Status, same.TargetId, same.Reason));
        Assert.Equal(theirs.Id.ToString(), repository.Git("rev-parse", "main"));
    }

    [Fact]
    public async Task Refusal_by_a_hook_is_a_result()
    {
        using var repository = new TestRepository();
        var hook = Path.Combine(repository.Git("rev-parse", "--absolute-git-dir"), "hooks", "pre-receive");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        await File.WriteAllTextAsync(hook, "#!/bin/sh\necho 'Policy: no push on Friday'\nexit 1\n", Cancellation);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var main = await remote.GetBranchAsync("main", Cancellation);
        var (commit, tree) = CreateVersion("1", main);

        var result = await remote.PushAsync(commit, tree, main, Cancellation);

        Assert.Equal((GitPushStatus.Rejected, null, "pre-receive hook declined"), (result.Status, result.TargetId, result.Reason));
        Assert.Equal(["Policy: no push on Friday"], result.ServerMessages);
        Assert.Empty(repository.Git("for-each-ref"));
    }

    [Fact]
    public async Task Readme_example_works()
    {
        var source = ReadResource("ReadmeExample.cs");
        var readme = ReadResource("README.md");
        Assert.Contains($"using GitEngineSharp;\n\n{GetRegion(source, "connect")}\n{GetRegion(source, "push")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "clone")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "edit")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "compare")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "disk")}\n{GetRegion(source, "synchronize")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "status")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "commit")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "version")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "merge")}\n```", readme, StringComparison.Ordinal);
        Assert.Contains($"```csharp\n{GetRegion(source, "cherry-pick")}\n```", readme, StringComparison.Ordinal);
        using (var example = ReadmeExample.Connect("token"))
        {
            Assert.True(example.IsPushSupported);
            Assert.True(example.IsForcePushSupported);
        }

        using var repository = new TestRepository();
        await using var server = await TestServer.StartAsync(GitHttpBackend.Serve(repository));
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        await ReadmeExample.RunAsync(remote, Cancellation);

        await ReadmeExample.CloneAsync(remote, Cancellation);
        Assert.Equal("README.md\nversion.txt", repository.Git("ls-tree", "-r", "--name-only", "main"));

        var path = Path.Join(repository.Root, "local");
        using var local = await remote.CloneAsync(path, cancellationToken: Cancellation);
        using var origin = GitRemote.Open(local, httpOptions: new GitHttpOptions { HttpClient = client });
        await ReadmeExample.SynchronizeAsync(local, origin, Cancellation);
        Assert.Equal(repository.Git("rev-parse", "main"), repository.Git("rev-parse", "copy-of-main"));

        ReadmeExample.ReadStatus(path, Cancellation);

        local.Configuration!.Set("user.name", "Ada");
        local.Configuration.Set("user.email", "ada@example.com");
        local.Configuration.Set("commit.gpgSign", "false");
        await File.WriteAllTextAsync(Path.Join(path, "new.txt"), "new\n", Cancellation);
        await ReadmeExample.CommitAsync(local, origin, Cancellation);
        Assert.Equal("Describe the change", repository.Git("log", "-1", "--format=%s", "main"));
        await ReadmeExample.SwitchAsync(path, Cancellation);
        ReadmeExample.ReadVersion(path, Cancellation);

        // The other branch starts before the last commit.
        repository.GitWithInput(
            "commit refs/heads/topic\ncommitter A <a@x> 1700000000 +0000\ndata 1\nm\nfrom main~1\nM 100644 inline README.md\ndata 8\n# Topic\n\n"u8,
            "fast-import", "--quiet");
        await ReadmeExample.MergeAsync(remote, Cancellation);
        Assert.Equal("Merge branch 'topic'", repository.Git("log", "-1", "--format=%s", "main"));
        Assert.Equal(repository.Git("rev-parse", "topic"), repository.Git("rev-parse", "main^2"));
        Assert.Equal("README.md\nnew.txt\nversion.txt", repository.Git("ls-tree", "-r", "--name-only", "main"));
        Assert.Equal("# Topic", repository.Git("show", "main:README.md"));

        repository.GitWithInput(
            """
            commit refs/heads/release
            committer A <a@x> 1700000000 +0000
            data 1
            m
            M 100644 inline old.txt
            data 1
            1
            commit refs/heads/main
            author B <b@x> 1600000000 +0200
            committer A <a@x> 1700000000 +0000
            data 4
            Fix

            from refs/heads/main^0
            M 100644 inline fix.txt
            data 1
            2

            """u8,
            "fast-import", "--quiet");
        await ReadmeExample.CherryPickAsync(remote, Cancellation);
        Assert.Equal("fix.txt\nold.txt", repository.Git("ls-tree", "-r", "--name-only", "release"));
        Assert.Equal(
            $"B 1600000000 Ada\nFix\n\n(cherry picked from commit {repository.Git("rev-parse", "main")})",
            repository.Git("log", "-1", "--format=%an %at %cn%n%B", "release").TrimEnd('\n'));
        repository.Git("fsck", "--strict", "main", "release");

        // Two commits change the same file: the server must also receive the first merged version.
        repository.GitWithInput(
            """
            reset refs/heads/topic
            commit refs/heads/topic
            committer A <a@x> 1700000000 +0000
            data 1
            0
            M 100644 inline d/text.txt
            data 18
            1
            2
            3
            4
            5
            6
            7
            8
            9

            commit refs/heads/main
            committer A <a@x> 1700000000 +0000
            data 1
            a
            from refs/heads/topic
            M 100644 inline d/text.txt
            data 18
            0
            2
            3
            4
            5
            6
            7
            8
            9

            commit refs/heads/topic
            committer A <a@x> 1700000000 +0000
            data 1
            b
            M 100644 inline d/text.txt
            data 18
            1
            2
            3
            4
            0
            6
            7
            8
            9

            commit refs/heads/topic
            committer A <a@x> 1700000000 +0000
            data 1
            c
            M 100644 inline d/text.txt
            data 18
            1
            2
            3
            4
            0
            6
            7
            8
            0

            """u8,
            "fast-import", "--quiet", "--force");
        var late = await remote.GetBranchAsync("topic", Cancellation);
        using var clone = await remote.CloneAsync(new GitFetchOptions { Branches = ["main", "topic"] }, Cancellation);
        await ReadmeExample.RebaseAsync(remote, Cancellation);
        Assert.Equal("c\nb\na\n0", repository.Git("log", "--format=%s", "topic"));
        Assert.Equal("0\n2\n3\n4\n0\n6\n7\n8\n9", repository.Git("show", "topic~1:d/text.txt"));
        Assert.Equal("0\n2\n3\n4\n0\n6\n7\n8\n0", repository.Git("show", "topic:d/text.txt"));
        repository.Git("fsck", "--strict", "--full");

        // The former commits can disappear: nothing that the new ones need is missing.
        repository.Git("reflog", "expire", "--expire=now", "--all");
        repository.Git("gc", "-q", "--prune=now");
        repository.Git("fsck", "--strict", "--full");

        // The branch has changed since it was read.
        var target = clone.FindReference("refs/remotes/origin/main")!.TargetId!.Value;
        var options = new GitRebaseOptions { Committer = new GitIdentity("A", "a@x", DateTimeOffset.UnixEpoch) };
        var rebase = clone.Rebase(clone.PlanRebase(late.CommitId!.Value, target, cancellationToken: Cancellation), options, Cancellation);
        Assert.Equal(GitPushStatus.ReferenceMoved, (await remote.ForcePushAsync(rebase, late, Cancellation)).Status);

        // A rebase with conflicts cannot be sent.
        var first = clone.ReadCommit(target, Cancellation).ParentIds[0];
        var stopped = clone.Rebase(new GitRebasePlan(target, [new(first)]), options, Cancellation);
        Assert.False(stopped.IsComplete);
        await Assert.ThrowsAsync<ArgumentException>(() => remote.ForcePushAsync(stopped, late, Cancellation));
    }

    [Theory]
    [InlineData("git@github.com:a/b.git", GitFeature.SshTransport)]
    [InlineData("ssh://user:s3cr3t-token@example.com/a", GitFeature.SshTransport)]
    [InlineData("git://example.com/a", GitFeature.GitProtocolTransport)]
    [InlineData("/srv/a.git", GitFeature.LocalTransport)]
    [InlineData("ext::sh -c s3cr3t-token", GitFeature.RemoteHelper)]
    public async Task Unsupported_transport_is_announced_then_refused(string url, GitFeature feature)
    {
        using var remote = new GitRemote(url);
        var main = new GitBranchTip("main", "refs/heads/main", null, GitHashAlgorithm.Sha1);
        var (commit, tree) = CreateVersion("1", main);

        Assert.False(remote.IsGetBranchSupported);
        Assert.False(remote.IsPushSupported);
        Assert.False(remote.IsForcePushSupported);
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.ForcePushAsync(commit, tree, main, Cancellation));
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.ForcePushAsync(commit.Id, main, Cancellation));
        Assert.False(remote.IsPushTagSupported);
        Assert.False(remote.IsDeleteTagSupported);
        var tag = GitTag.Create("v1", commit.Id, Identity, "m");
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.PushTagAsync(tag, Cancellation));
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.PushTagAsync("v1", commit.Id, Cancellation));
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.DeleteTagAsync("v1", commit.Id, Cancellation));
        Assert.False(remote.IsCloneSupported);
        Assert.False(remote.IsFetchSupported);
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.CloneAsync(cancellationToken: Cancellation));
        using var repository = new GitRepository(GitHashAlgorithm.Sha1);
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.FetchAsync(repository, cancellationToken: Cancellation));
        var reading = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.GetBranchAsync("main", Cancellation));
        var pushing = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.PushAsync(commit, tree, main, Cancellation));

        Assert.Equal((feature, feature), (reading.Feature, pushing.Feature));
        Assert.DoesNotContain(Secret, reading.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://example.com/a")]
    [InlineData("https://")]
    [InlineData("https://user:s3cr3t-token@example.com/a")]
    [InlineData("https://user:s3cr3t-token@exa mple.com/a")]
    [InlineData("")]
    public void Unsuitable_urls_are_refused_without_being_shown(string url)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() => new GitRemote(url));

        Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inconsistent_arguments_are_refused_before_any_connection()
    {
        // No server listens there: a connection would give another error.
        using var remote = new GitRemote("https://localhost:1/a");
        var main = new GitBranchTip("main", "refs/heads/main", ObjectId.Parse(new string('1', 40)), GitHashAlgorithm.Sha1);
        var (commit, tree) = CreateVersion("1", main);
        var (_, otherTree) = CreateVersion("2", main);
        var orphan = GitCommit.Create(tree.Id, [], Identity, Identity, "m");
        var sha256 = new GitBranchTip("main", "refs/heads/main", null, GitHashAlgorithm.Sha256);

        await Assert.ThrowsAsync<ArgumentException>(() => remote.PushAsync(commit, otherTree, main, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => remote.PushAsync(orphan, tree, main, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => remote.PushAsync(commit, tree, sha256, Cancellation));
        foreach (var name in new[] { "", "refs/heads/main", "a..b", "a b", "/a", "a.lock" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => remote.GetBranchAsync(name, Cancellation));
        }

        await Assert.ThrowsAsync<HttpRequestException>(() => remote.PushAsync(commit, tree, main, Cancellation));
    }

    [Theory]
    [InlineData(500, null)]
    [InlineData(504, "")]
    [InlineData(200, "")]
    [InlineData(200, "000eunpack ok\n")]
    [InlineData(200, "garbage")]
    public async Task Missing_answer_after_the_sending_gives_an_unknown_outcome(int status, string? body)
    {
        var received = 0L;
        await using var server = await StartFakeAsync(async context =>
        {
            received = await CountAsync(context.Request.Body);
            context.Response.StatusCode = status;
            await context.Response.WriteAsync(body ?? "");
        });

        Assert.IsAssignableFrom<GitException>((await Assert.ThrowsAsync<GitPushOutcomeUnknownException>(() => PushAsync(server))).InnerException);
        Assert.NotEqual(0, received);
    }

    [Fact]
    public async Task Connection_lost_or_canceled_after_the_sending_gives_an_unknown_outcome()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var pushes = 0;
        await using var server = await StartFakeAsync(async context =>
        {
            await CountAsync(context.Request.Body);
            if (Interlocked.Increment(ref pushes) == 1)
            {
                context.Abort();
            }
            else
            {
                await cancellation.CancelAsync();
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
            }
        });

        await Assert.ThrowsAsync<GitPushOutcomeUnknownException>(() => PushAsync(server));
        var canceled = await Assert.ThrowsAsync<GitPushOutcomeUnknownException>(() => PushAsync(server, cancellationToken: cancellation.Token));

        // Nothing is sent again automatically.
        Assert.Equal(2, pushes);
        Assert.IsAssignableFrom<OperationCanceledException>(canceled.InnerException);
    }

    [Fact]
    public async Task Connection_lost_during_the_sending_is_an_ordinary_failure()
    {
        await using var server = await StartFakeAsync(async context =>
        {
            await context.Request.Body.ReadExactlyAsync(new byte[1000]);
            context.Abort();
        });

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => PushAsync(server, new byte[20_000_000]));
    }

    [Fact]
    public async Task Refusal_by_the_http_server_is_an_ordinary_failure()
    {
        await using var server = await StartFakeAsync(async context =>
        {
            await CountAsync(context.Request.Body);
            context.Response.StatusCode = 403;
        });

        await Assert.ThrowsAsync<GitHttpException>(() => PushAsync(server));
    }

    [Fact]
    public async Task Server_that_does_something_else_is_not_presented_as_an_update()
    {
        await using var server = await StartFakeAsync(async context =>
        {
            await CountAsync(context.Request.Body);
            await context.Response.Body.WriteAsync(CreateReport("ok refs/heads/main", "option refname refs/for/main"));
        });

        var result = await PushAsync(server);

        Assert.Equal(GitPushStatus.AcceptedDifferently, result.Status);
        Assert.StartsWith("The server changed 'refs/for/main' to ", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Secret_sent_back_by_the_server_is_never_shown()
    {
        await using var refusing = await StartFakeAsync(async context =>
        {
            await CountAsync(context.Request.Body);
            byte[] report = CreateReport($"ng refs/heads/main bad {Secret}");
            await context.Response.Body.WriteAsync(report);
        });
        await using var failing = await StartFakeAsync(async context =>
        {
            await CountAsync(context.Request.Body);
            await context.Response.Body.WriteAsync(Packet($"ERR bad {Secret}"));
        });
        await using var closed = await TestServer.StartAsync(async context =>
        {
            context.Response.ContentType = "application/x-git-receive-pack-advertisement";
            byte[] refusal = [.. Packet("# service=git-receive-pack\n"), .. "0000"u8, .. Packet($"ERR bad {context.Request.Headers.Authorization}")];
            await context.Response.Body.WriteAsync(refusal);
        });

        var result = await PushAsync(refusing);
        var unknown = await Assert.ThrowsAsync<GitPushOutcomeUnknownException>(() => PushAsync(failing));
        var refused = await Assert.ThrowsAsync<GitServerException>(() => PushAsync(closed));

        Assert.Equal("bad ***", result.Reason);
        Assert.Equal(["message ***"], result.ServerMessages);
        Assert.Contains("bad ***", unknown.InnerException!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, unknown.ToString(), StringComparison.Ordinal);
        Assert.EndsWith("bad Basic ***", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Secret_in_a_malformed_answer_is_never_shown()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var answering = Task.Run(
            async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(Cancellation);
                await client.GetStream().ReadAtLeastAsync(new byte[4096], 1, cancellationToken: Cancellation);
                var body = Encoding.ASCII.GetString([.. Packet("# service=git-receive-pack\n"), .. "0000"u8]);
                await client.GetStream().WriteAsync(
                    Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Type: application/x-git-receive-pack-advertisement\r\nTransfer-Encoding: chunked\r\n\r\n"
                        + $"{body.Length:x}\r\n{body}\r\n{Secret}\r\n"),
                    Cancellation);
            },
            Cancellation);
        using var remote = new GitRemote(
            $"http://{listener.LocalEndpoint}/repo", GitCredentials.Basic("user", Secret), httpOptions: new GitHttpOptions { AllowUnencryptedHttp = true });

        var error = await Assert.ThrowsAnyAsync<IOException>(() => remote.GetBranchAsync("main", Cancellation));

        await answering;
        Assert.Contains("***", error.Message, StringComparison.Ordinal);
    }

    private static GitRemote Connect(TestServer server, HttpClient client) =>
        new(new Uri(server.Uri, "repo").AbsoluteUri, GitCredentials.Basic("user", Secret), httpOptions: new GitHttpOptions { HttpClient = client });

    private static (GitCommit Commit, GitTreeSnapshot Tree) CreateVersion(string content, GitBranchTip branch) =>
        CreateVersion(Encoding.UTF8.GetBytes(content), branch);

    private static (GitCommit Commit, GitTreeSnapshot Tree) CreateVersion(byte[] content, GitBranchTip branch)
    {
        var files = new GitTreeBuilder(branch.HashAlgorithm);
        files.AddFile("file", content);
        var tree = files.Build();
        ObjectId[] parents = branch.CommitId is { } last ? [last] : [];
        return (GitCommit.Create(tree.Id, parents, Identity, Identity, "m"), tree);
    }

    private static async Task<GitPushResult> PushAsync(TestServer server, byte[]? content = null, CancellationToken? cancellationToken = null)
    {
        // Contents that do not compress, so that the size sent is known.
        new Random(1).NextBytes(content ??= new byte[10]);
        using var client = TestServer.CreateClient();
        using var remote = Connect(server, client);
        var main = await remote.GetBranchAsync("main", Cancellation);
        var (commit, tree) = CreateVersion(content, main);
        return await remote.PushAsync(commit, tree, main, cancellationToken ?? Cancellation);
    }

    /// <summary>Starts a server with an empty repository, whose answers to a push are chosen by the test.</summary>
    private static Task<TestServer> StartFakeAsync(RequestDelegate answer) => TestServer.StartAsync(async context =>
    {
        var isPush = context.Request.Method == "POST";
        context.Response.ContentType = $"application/x-git-receive-pack-{(isPush ? "result" : "advertisement")}";
        if (isPush)
        {
            await answer(context);
            return;
        }

        byte[] advertisement =
        [
            .. Packet("# service=git-receive-pack\n"), .. "0000"u8,
            .. Packet($"{Null} capabilities^{{}}\0report-status-v2 side-band-64k\n"), .. "0000"u8,
        ];
        await context.Response.Body.WriteAsync(advertisement);
    });

    private static byte[] CreateReport(params string[] lines) =>
    [
        .. Packet([2, .. Encoding.UTF8.GetBytes($"message {Secret}\n")]),
        .. Packet([1, .. Packet("unpack ok\n"), .. lines.SelectMany(l => Packet(l + "\n")), .. "0000"u8]), .. "0000"u8,
    ];

    private static byte[] Packet(string text) => Packet(Encoding.UTF8.GetBytes(text));

    private static byte[] Packet(byte[] data)
    {
        var writer = new ArrayBufferWriter<byte>();
        PacketWriter.WritePacket(writer, data);
        return writer.WrittenSpan.ToArray();
    }

    private static async Task<long> CountAsync(Stream stream)
    {
        var count = 0L;
        var buffer = new byte[65536];
        while (await stream.ReadAsync(buffer) is > 0 and var read)
        {
            count += read;
        }

        return count;
    }

    private static string GetRegion(string source, string name)
    {
        var start = source.IndexOf($"// <{name}>\n", StringComparison.Ordinal);
        var end = source.IndexOf($"// </{name}>", StringComparison.Ordinal);
        var lines = source[start..end].Split('\n')[1..^1];
        return string.Join('\n', lines.Select(l => l.Length > 8 ? l[8..] : "")).TrimEnd();
    }

    private static string ReadResource(string name)
    {
        using var reader = new StreamReader(typeof(GitRemoteTests).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
