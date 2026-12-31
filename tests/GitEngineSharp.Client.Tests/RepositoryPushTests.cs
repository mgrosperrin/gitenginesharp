using GitEngineSharp.Tests;

namespace GitEngineSharp.Client.Tests;

public class RepositoryPushTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Push_has_the_same_effect_as_with_Git(GitHashAlgorithm algorithm)
    {
        await using var server = await FetchServer.StartAsync(algorithm: algorithm);
        var git = server.Repository;
        git.Git("clone", "-q", "--bare", git.Path, Path.Join(git.Root, "other-server"));
        var otherServer = new LocalRepository(git, Path.Join(git.Root, "other-server"));
        var (theirs, ours) = (LocalRepository.Clone(git, "theirs"), LocalRepository.Clone(git, "ours"));
        theirs.Git("remote", "set-url", "origin", $"file://{otherServer.FullPath}");
        ours.Git("remote", "set-url", "origin", server.Url);
        using var repository = ours.Open();
        using var remote = GitRemote.Open(repository, httpOptions: server.HttpOptions);

        await PushAsync("main", GitPushStatus.AlreadyUpToDate);
        Commit(3);
        await PushAsync("main", GitPushStatus.Updated);

        // The local reference is late.
        Run("update-ref", "refs/remotes/origin/main", "HEAD~1");
        await PushAsync("main", GitPushStatus.AlreadyUpToDate);

        // A new branch, with a merge, under another name.
        Run("checkout", "-q", "-b", "topic", "HEAD~2");
        Commit(1);
        Run("merge", "-q", "-m", "merge", "main~1", "origin/other");
        await PushAsync("topic", GitPushStatus.Updated);
        await PushAsync("topic", GitPushStatus.Updated, "team/topic");

        // The history is rewritten.
        var before = repository.FindReference("refs/heads/topic")!.TargetId!.Value;
        Run("reset", "-q", "--hard", "HEAD~1");
        Commit(1);
        await PushAsync("topic", GitPushStatus.ReferenceMoved);
        Assert.Equal(
            GitPushStatus.ReferenceMoved,
            (await remote.PushAsync(repository, "topic", new GitPushOptions { ReplacedCommitId = server.Resolve("main") }, Cancellation)).Status);
        Assert.Equal(before, server.Resolve("topic"));
        await PushAsync("topic", GitPushStatus.Updated, "topic", before);

        // Rules that store nothing, or elsewhere.
        Run("config", "--replace-all", "remote.origin.fetch", "refs/heads/m*:refs/mine/*");
        repository.Configuration!.Reload();
        Commit(1);
        await PushAsync("topic", GitPushStatus.Updated);
        await PushAsync("topic", GitPushStatus.Updated, "mirror");
        Assert.NotNull(repository.FindReference("refs/mine/irror"));

        void Run(params string[] arguments)
        {
            theirs.Git(arguments);
            ours.Git(arguments);
        }

        void Commit(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var name = Guid.NewGuid().ToString();
                foreach (var local in new[] { theirs, ours })
                {
                    File.WriteAllText(Path.Join(Directory.CreateDirectory(Path.Join(local.FullPath, "directory", "new")).FullName, $"{i}"), name);
                    local.Git("add", ".");
                    local.Git("commit", "-q", "-m", name);
                }
            }
        }

        async Task PushAsync(string name, GitPushStatus status, string? target = null, ObjectId? replacedId = null)
        {
            var result = await remote.PushAsync(
                repository, name, new GitPushOptions { RemoteBranchName = target, ReplacedCommitId = replacedId }, Cancellation);
            var force = replacedId is null ? "--no-force" : $"--force-with-lease={target}:{replacedId}";
            var (exitCode, _) = git.TryRun("-C", theirs.FullPath, "push", force, "origin", $"{name}:{target ?? name}");
            Assert.Equal((status, status == GitPushStatus.ReferenceMoved ? 1 : 0), (result.Status, exitCode));
            Assert.Null(result.TrackingFailure);
            Assert.Equal(status == GitPushStatus.ReferenceMoved, result.Reason is not null);
            Assert.Equal(theirs.GetState($"file://{otherServer.FullPath}"), ours.GetState(server.Url), ignoreLineEndingDifferences: true);
            Assert.Equal(otherServer.Git("for-each-ref"), git.Git("for-each-ref"));
            git.Git("fsck", "--connectivity-only");
            ours.AssertClean();
        }
    }

    [Fact]
    public async Task Repository_in_memory_is_pushed()
    {
        await using var server = await FetchServer.StartAsync();
        using var clone = await server.Remote.CloneAsync(cancellationToken: Cancellation);
        await using var target = await FetchServer.StartAsync(commits: 0);

        var result = await target.Remote.PushAsync(clone, "main", new GitPushOptions { RemoteName = "backup" }, Cancellation);
        Assert.Equal((GitPushStatus.Updated, null), (result.Status, result.TrackingFailure));
        Assert.Equal(server.Resolve("main"), target.Resolve("main"));
        Assert.Equal(target.Resolve("main"), clone.FindReference("refs/remotes/backup/main")!.TargetId);
        target.Repository.Git("fsck", "--connectivity-only");

        // The name is taken by a directory.
        result = await target.Remote.PushAsync(clone, "main", new GitPushOptions { RemoteBranchName = "x", RemoteName = "origin/main" }, Cancellation);
        Assert.Equal(GitPushStatus.Updated, result.Status);
        Assert.Contains("conflicts", result.TrackingFailure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Push_to_a_URL_changes_no_local_reference(bool isOrigin)
    {
        await using var server = await FetchServer.StartAsync();
        var local = LocalRepository.Clone(server.Repository, "local");
        local.Git("config", "remote.origin.url", isOrigin ? server.Url : "https://elsewhere.example.com/a");

        // These settings only matter for a push to "origin".
        local.Git("config", "remote.origin.mirror", "true");
        local.Git("config", "remote.origin.push", "refs/heads/main:refs/heads/other");
        local.Git("commit", "-q", "--allow-empty", "-m", "mine");
        var state = local.GetState(server.Url);
        using var repository = local.Open();
        var result = await server.Remote.PushAsync(repository, "main", null, Cancellation);
        Assert.Equal((GitPushStatus.Updated, null), (result.Status, result.TrackingFailure));
        Assert.Equal(repository.Head.TargetId, server.Resolve("main"));

        // Git does the same.
        server.Repository.Git("-C", local.FullPath, "push", $"file://{server.Repository.Path}", "main:by-git");
        Assert.Equal(state, local.GetState(server.Url));

        local.Git("config", "url.https://elsewhere.example.com/.pushInsteadOf", server.Url[..12]);
        repository.Configuration!.Reload();
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => server.Remote.PushAsync(repository, "main", null, Cancellation));
    }

    [Fact]
    public async Task Commits_of_the_server_are_never_lost()
    {
        await using var server = await FetchServer.StartAsync();
        var local = LocalRepository.Clone(server.Repository, "local", "--depth=1");
        local.Git("remote", "set-url", "origin", server.Url);
        local.Git("commit", "-q", "--allow-empty", "-m", "mine");
        using var repository = local.Open();

        // Someone else has pushed.
        server.Commit("main", 1);
        var main = server.Resolve("main");
        var state = local.GetState(server.Url);
        var result = await server.Remote.PushAsync(repository, "main", null, Cancellation);
        Assert.Equal((GitPushStatus.ReferenceMoved, main), (result.Status, result.TargetId));
        Assert.Contains("Fetch them first", result.Reason, StringComparison.Ordinal);

        // The server does not have the limit of the history.
        await using var empty = await FetchServer.StartAsync(commits: 0);
        await Assert.ThrowsAsync<GitTruncatedHistoryException>(() => empty.Remote.PushAsync(repository, "main", null, Cancellation));
        Assert.Equal("", empty.Repository.Git("for-each-ref"));

        await Assert.ThrowsAsync<GitException>(() => server.Remote.PushAsync(repository, "missing", null, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(() => server.Remote.PushAsync(repository, "a..b", null, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(
            () => server.Remote.PushAsync(repository, "main", new GitPushOptions { RemoteBranchName = "-x" }, Cancellation));
        await Assert.ThrowsAsync<ArgumentException>(
            () => server.Remote.PushAsync(repository, "main", new GitPushOptions { ReplacedCommitId = ObjectId.Null(GitHashAlgorithm.Sha1) }, Cancellation));
        Assert.Equal((main, state), (server.Resolve("main"), local.GetState(server.Url)));

        // With a truncated history, a push still works on top of what the server has.
        await server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin" }, Cancellation);
        Assert.Equal(
            GitPushStatus.Updated,
            (await server.Remote.PushAsync(repository, "main", new GitPushOptions { RemoteBranchName = "mine" }, Cancellation)).Status);
        server.Repository.Git("fsck", "--connectivity-only");
        Assert.Equal(6, server.Repository.Git("rev-list", "mine").Split('\n').Length);
    }

    [Fact]
    public async Task What_Git_would_do_differently_is_refused()
    {
        await using var server = await FetchServer.StartAsync();
        var local = LocalRepository.Clone(server.Repository, "local");
        local.Git("remote", "set-url", "origin", server.Url);
        local.Git("commit", "-q", "--allow-empty", "-m", "mine");
        local.Git("config", "remote.origin.push", "refs/heads/main:refs/heads/other");
        var state = local.GetState(server.Url);
        var before = server.Resolve("main");
        using (var repository = local.Open())
        {
            using var remote = GitRemote.Open(repository, httpOptions: server.HttpOptions);
            var error = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => remote.PushAsync(repository, "main", null, Cancellation));
            Assert.Equal(GitFeature.TransferSetting, error.Feature);

            local.AddHook("pre-push");
            var options = new GitPushOptions { RemoteBranchName = "main" };
            foreach (var other in new[] { remote, server.Remote })
            {
                error = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => other.PushAsync(repository, "main", options, Cancellation));
                Assert.Equal(GitFeature.Hook, error.Feature);
            }

            Assert.False(remote.IsPushSupported);
            Assert.Equal((before, state), (server.Resolve("main"), local.GetState(server.Url)));
        }

        using (var repository = local.Open(new GitRepositoryOptions { Hooks = GitUnsupportedFeatureBehavior.Ignore }))
        {
            using var remote = GitRemote.Open(repository, httpOptions: server.HttpOptions);
            Assert.True(remote.IsPushSupported);

            // Another program holds the local reference: the push has succeeded nevertheless.
            var path = Path.Join(local.GitDirectory, "refs", "remotes", "origin", "main.lock");
            await File.WriteAllTextAsync(path, "", Cancellation);
            var result = await remote.PushAsync(repository, "main", new GitPushOptions { RemoteBranchName = "main" }, Cancellation);
            Assert.Equal(GitPushStatus.Updated, result.Status);
            Assert.Contains("is locked", result.TrackingFailure, StringComparison.Ordinal);
            Assert.Equal(before, repository.FindReference("refs/remotes/origin/main")!.TargetId);
        }
    }
}
