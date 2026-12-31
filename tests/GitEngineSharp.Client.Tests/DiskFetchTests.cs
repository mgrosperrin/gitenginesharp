using GitEngineSharp.Tests;

namespace GitEngineSharp.Client.Tests;

public class DiskFetchTests(DiskFetchTests.Situation situation) : IClassFixture<DiskFetchTests.Situation>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Configuration keys and values, options of "git fetch", branches.</summary>
    public static TheoryData<string[], string[], string[]> Situations => new()
    {
        { [], [], [] },
        { [], [], ["main"] },
        { [], [], ["other", "main"] },
        { [], ["--tags"], [] },
        { [], ["--no-tags"], [] },
        { [], ["--prune"], [] },
        { [], ["--depth=1"], [] },
        { ["remote.origin.prune", "true", "remote.origin.pruneTags", "true", "remote.origin.tagOpt", "--no-tags"], [], [] },
        { ["fetch.prune", "true", "remote.origin.tagOpt", "--tags"], [], [] },
        { ["remote.origin.fetch", "refs/heads/*:refs/remotes/origin/*"], [], [] },
        { ["remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*", "remote.origin.fetch", "^refs/heads/o*"], ["--prune"], [] },
        { ["remote.origin.fetch", "+refs/heads/o*r:refs/remotes/origin/x*y"], [], [] },
        { ["remote.origin.fetch", "refs/foo/bar:refs/bar/foo", "remote.origin.fetch", "+refs/tags/v1:refs/tags/v1", "remote.origin.fetch", "other:copy"], [], [] },
        { ["remote.origin.fetch", "other", "remote.origin.fetch", "HEAD:refs/remotes/origin/current"], [], [] },
        { ["remote.origin.fetch", "other", "branch.main.merge", ""], [], [] },
        { ["remote.origin.fetch", ""], [], [] },
        { ["branch.main.merge", "refs/foo/bar"], [], [] },
        { ["branch.main.remote", "elsewhere"], [], [] },
        { ["fetch.unpackLimit", "2"], [], [] },
        { ["transfer.unpackLimit", "1000", "fetch.unpackLimit", "-1"], [], [] },
        { ["core.logAllRefUpdates", "always"], [], [] },
    };

    [Theory]
    [MemberData(nameof(Situations))]
    public async Task Fetch_gives_the_same_result_as_Git(string[] settings, string[] arguments, string[] branches)
    {
        var server = situation.Server;
        var name = Guid.NewGuid().ToString("N")[..8];
        var (theirs, ours) = (situation.Origin.Copy($"{name}-theirs"), situation.Origin.Copy($"{name}-ours"));
        var url = $"file://{server.Repository.Path}";
        foreach (var repository in new[] { theirs, ours })
        {
            foreach (var key in settings.Where((_, i) => i % 2 == 0).Distinct())
            {
                server.Repository.TryRun("-C", repository.FullPath, "config", "--unset-all", key);
            }

            foreach (var pair in settings.Chunk(2).Where(p => p[1].Length > 0))
            {
                repository.Git("config", "--add", pair[0], pair[1]);
            }
        }

        ours.Git("config", "remote.origin.url", server.Url);
        server.Repository.Environment["GIT_REFLOG_ACTION"] = string.Join(' ', ["fetch", "origin", .. branches]);
        server.Repository.TryRun(["-C", theirs.FullPath, "fetch", .. arguments, "origin", .. branches]);
        using (var repository = ours.Open())
        {
            var result = await server.Remote.FetchAsync(
                repository,
                new GitFetchOptions
                {
                    RemoteName = "origin",
                    Branches = branches.Length == 0 ? null : branches,
                    Tags = arguments.Contains("--tags") ? GitTagFetchMode.All : arguments.Contains("--no-tags") ? GitTagFetchMode.None : null,
                    Prune = arguments.Contains("--prune") ? true : null,
                    Depth = arguments.Contains("--depth=1") ? 1 : null,
                },
                Cancellation);
            foreach (var update in result.Updates.Where(u => u.Status != GitReferenceUpdateStatus.Rejected))
            {
                Assert.Equal(update.NewId, repository.FindReference(update.Name)?.TargetId);
            }
        }

        if (branches.Length > 0)
        {
            // Tags are also followed here, as in memory.
            foreach (var tag in theirs.Git("tag").Split('\n').Except(ours.Git("tag").Split('\n')).ToList())
            {
                Assert.Fail($"The tag {tag} is missing.");
            }

            foreach (var tag in ours.Git("tag").Split('\n').Except(theirs.Git("tag").Split('\n')).ToList())
            {
                ours.Git("tag", "-d", tag);
            }

            var path = Path.Join(ours.GitDirectory, "FETCH_HEAD");
            File.WriteAllLines(path, File.ReadAllLines(path).Where(l => !l.Contains("\ttag '", StringComparison.Ordinal)));
        }

        Assert.Equal(theirs.GetState(url), ours.GetState(server.Url), ignoreLineEndingDifferences: true);
        ours.AssertClean();
    }

    /// <summary>What Git does with a URL, whether or not it is that of "origin".</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true, "main", "other")]
    [InlineData(false, "main")]
    [InlineData(true, "--tags")]
    [InlineData(true, "--prune")]
    [InlineData(true, "branch.main.merge=refs/heads/other")]
    [InlineData(true, "branch.main.merge=refs/heads/other", "branch.main.remote=<url>")]
    public async Task Fetch_by_URL_does_not_use_the_configuration_of_a_server(bool isOrigin, params string[] arguments)
    {
        var server = situation.Server;
        var name = Guid.NewGuid().ToString("N")[..8];
        var (theirs, ours) = (situation.Origin.Copy($"{name}-theirs"), situation.Origin.Copy($"{name}-ours"));
        var url = $"file://{server.Repository.Path}";
        foreach (var (local, address) in new[] { (theirs, url), (ours, server.Url) })
        {
            local.Git("config", "remote.origin.url", isOrigin ? address : "https://elsewhere.example.com/a");
            local.Git("config", "remote.origin.prune", "true");
            local.Git("config", "remote.origin.pruneTags", "true");
            local.Git("config", "remote.origin.tagOpt", isOrigin ? "--tags" : "--no-tags");
            local.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
            local.Git("update-ref", "refs/remotes/origin/only-on-origin", "HEAD");
            foreach (var setting in arguments.Where(a => a.Contains('=', StringComparison.Ordinal)))
            {
                var separator = setting.IndexOf('=', StringComparison.Ordinal);
                local.Git("config", setting[..separator], setting[(separator + 1)..].Replace("<url>", address, StringComparison.Ordinal));
            }
        }

        var branches = arguments.Where(a => !a.StartsWith('-') && !a.Contains('=', StringComparison.Ordinal)).ToArray();
        server.Repository.Environment["GIT_REFLOG_ACTION"] = string.Join(' ', ["fetch", url, .. branches]);

        // Git fails after the fetch if a tag exists with another value.
        server.Repository.TryRun(["-C", theirs.FullPath, "fetch", .. arguments.Where(a => a.StartsWith('-')), url, .. branches]);
        using (var repository = ours.Open())
        {
            await server.Remote.FetchAsync(
                repository,
                new GitFetchOptions
                {
                    Branches = branches.Length == 0 ? null : branches,
                    Tags = arguments.Contains("--tags") ? GitTagFetchMode.All : null,
                    Prune = arguments.Contains("--prune") ? true : null,
                },
                Cancellation);
            Assert.NotNull(repository.FindReference("refs/remotes/origin/only-on-origin"));
        }

        Assert.Equal(theirs.GetState(url), ours.GetState(server.Url), ignoreLineEndingDifferences: true);
        ours.AssertClean();
    }

    [Fact]
    public async Task Fetch_by_URL_refuses_settings_that_would_change_it()
    {
        var server = situation.Server;
        foreach (var (key, value) in new[] { ("fetch.pruneTags", "true"), ("url.https://elsewhere.example.com/.insteadOf", server.Url[..12]) })
        {
            var local = situation.Origin.Copy(Guid.NewGuid().ToString("N")[..8]);
            local.Git("config", key, value);
            var state = local.GetState(server.Url);
            using var repository = local.Open();
            var error = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => server.Remote.FetchAsync(repository, null, Cancellation));
            Assert.Equal(GitFeature.TransferSetting, error.Feature);
            Assert.Equal(state, local.GetState(server.Url));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Limits_of_the_history_are_the_same_as_with_Git(bool isBare)
    {
        await using var server = await FetchServer.StartAsync();
        var origin = LocalRepository.Clone(server.Repository, "origin", isBare ? ["--depth=2", "--bare"] : ["--depth=2", "--no-single-branch"]);
        origin.Git("config", "--replace-all", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
        var (theirs, ours) = (origin.Copy("theirs"), origin.Copy("ours"));
        ours.Git("config", "remote.origin.url", server.Url);
        server.Repository.Environment["GIT_REFLOG_ACTION"] = "fetch origin";
        server.Commit("main", 2);
        foreach (var (argument, depth) in new (string, int?)[] { ("--tags", null), ("--depth=1", 1), ("--unshallow", GitFetchOptions.UnlimitedDepth) })
        {
            theirs.Git("fetch", argument, "origin");
            using var repository = ours.Open();
            await server.Remote.FetchAsync(
                repository, new GitFetchOptions { RemoteName = "origin", Depth = depth, Tags = depth is null ? GitTagFetchMode.All : null }, Cancellation);
            Assert.Equal(theirs.GetState($"file://{server.Repository.Path}"), ours.GetState(server.Url), ignoreLineEndingDifferences: true);
            ours.AssertClean();
        }

        Assert.False(File.Exists(Path.Join(ours.GitDirectory, "shallow")));
    }

    [Fact]
    public async Task Failures_change_nothing()
    {
        await using var server = await FetchServer.StartAsync();
        var local = LocalRepository.Clone(server.Repository, "local", "--depth=1", "--no-single-branch");
        local.Git("config", "remote.origin.url", server.Url);
        server.Commit("main", 1);
        server.Repository.Git("tag", "-a", "-m", "m", "v2", "main~1");
        var state = local.GetState(server.Url);
        using var repository = local.Open();

        // The request of the tags fails.
        server.MaxUploadCount = 1;
        await Assert.ThrowsAsync<GitHttpException>(
            () => server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin", Branches = ["main"], Depth = 2 }, Cancellation));
        AssertUnchanged();
        server.MaxUploadCount = int.MaxValue;

        // The pack is too large.
        await Assert.ThrowsAsync<GitInvalidDataException>(
            () => server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin", MaxPackLength = 100 }, Cancellation));
        AssertUnchanged();

        // Another program holds a lock.
        foreach (var name in new[] { "shallow", "FETCH_HEAD", "refs/remotes/origin/main" })
        {
            var path = Path.Join(local.GitDirectory, name + ".lock");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "", Cancellation);
            await Assert.ThrowsAsync<GitLockedException>(
                () => server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin", Depth = GitFetchOptions.UnlimitedDepth }, Cancellation));
            Assert.Equal("", await File.ReadAllTextAsync(path, Cancellation));
            File.Delete(path);
            Assert.Equal(state.Split("\nLoose")[0], local.GetState(server.Url).Split("\nLoose")[0]);
            local.AssertClean();
        }

        // The operation is canceled while the pack arrives.
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        server.BeforeUpload = source.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin" }, source.Token));
        local.AssertClean();
        server.BeforeUpload = null;
        Assert.NotEmpty((await server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin" }, Cancellation)).Updates);

        void AssertUnchanged()
        {
            Assert.Equal(state, local.GetState(server.Url));
            local.AssertClean();
        }
    }

    [Fact]
    public async Task Branch_that_is_checked_out_is_protected()
    {
        var server = situation.Server;
        var local = situation.Origin.Copy("checked-out");
        local.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/heads/*");
        local.Git("branch", "gone/new");
        local.Git("worktree", "add", "-q", Path.Join(server.Repository.Root, "worktree"), "gone/new");
        local.Git("checkout", "-q", "-b", "mine");
        var state = local.GetState(server.Url);

        using (var repository = local.Open())
        {
            var error = await Assert.ThrowsAsync<GitException>(() => server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin" }, Cancellation));
            Assert.Contains("'refs/heads/gone/new', which is checked out", error.Message, StringComparison.Ordinal);
            Assert.Equal(state, local.GetState(server.Url));
        }

        // A branch that would be forgotten stays too.
        local.Git("worktree", "remove", "--force", Path.Join(server.Repository.Root, "worktree"));
        using (var repository = local.Open())
        {
            var result = await server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin", Prune = true }, Cancellation);
            var rejected = Assert.Single(result.Updates, u => u.Status == GitReferenceUpdateStatus.Rejected);
            Assert.Equal("refs/heads/mine", rejected.Name.ToString());
            Assert.Equal(server.Resolve("main"), repository.FindReference("refs/heads/main")!.TargetId);
        }
    }

    [Fact]
    public async Task Objects_left_by_an_interrupted_program_are_completed()
    {
        var server = situation.Server;
        var local = situation.Origin.Copy("incomplete");
        var tip = server.Repository.Git("rev-parse", "main");
        var content = server.Repository.Run([], "cat-file", "commit", tip);
        var path = Path.Join(server.Repository.Root, "commit");
        await File.WriteAllBytesAsync(path, content, Cancellation);
        Assert.Equal(tip, local.Git("hash-object", "-t", "commit", "-w", path));

        using (var repository = local.Open())
        {
            await server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin", Prune = true }, Cancellation);
            Assert.Equal(tip, repository.FindReference("refs/remotes/origin/main")!.TargetId.ToString());
        }

        local.AssertClean();
    }

    /// <summary>A clone, whose server was then changed in all possible ways. The tests only use copies of the clone.</summary>
    public sealed class Situation : IAsyncLifetime
    {
        internal FetchServer Server { get; private set; } = null!;

        internal LocalRepository Origin { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            Server = await FetchServer.StartAsync();
            var git = Server.Repository;
            git.Git("branch", "gone");
            git.Git("tag", "gone", "other");
            Origin = LocalRepository.Clone(git, "clone");
            Origin.Git("tag", "local");

            Server.Commit("main", 2);
            git.Git("tag", "light", "main~1");
            git.Git("tag", "-a", "-m", "m", "annotated", "main");
            git.Git("tag", "-f", "v1", "main~2");
            git.Git("tag", "elsewhere", git.Git("commit-tree", "-m", "x", "main^{tree}"));
            git.Git("branch", "-f", "other", git.Git("commit-tree", "-p", "other~1", "-m", "rewritten", "main^{tree}"));
            git.Git("branch", "-D", "gone");
            git.Git("tag", "-d", "gone");
            git.Git("branch", "gone/new", "main~1");
            git.Git("update-ref", "refs/foo/bar", "main~1");
        }

        public ValueTask DisposeAsync() => Server.DisposeAsync();
    }
}
