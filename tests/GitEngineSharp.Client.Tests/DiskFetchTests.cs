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
            Assert.Equal("refs/remotes/origin/main", repository.FindReference("refs/remotes/origin/HEAD")!.SymbolicTarget.ToString());
            AddRemoteHead(server.Repository, theirs);
            Assert.Equal(theirs.GetState($"file://{server.Repository.Path}"), ours.GetState(server.Url), ignoreLineEndingDifferences: true);
            ours.AssertClean();
        }

        Assert.False(File.Exists(Path.Join(ours.GitDirectory, "shallow")));
    }

    [Fact]
    public async Task Branch_named_HEAD_does_not_make_a_loop()
    {
        await using var server = await FetchServer.StartAsync();
        var local = LocalRepository.Clone(server.Repository, "local");
        local.Git("config", "remote.origin.url", server.Url);
        local.Git("config", "remote.origin.followRemoteHEAD", "always");
        server.Repository.Git("update-ref", "refs/heads/HEAD", "refs/heads/main");
        server.Repository.Git("symbolic-ref", "HEAD", "refs/heads/HEAD");
        using var repository = local.Open();
        await server.Remote.FetchAsync(repository, new GitFetchOptions { RemoteName = "origin" }, Cancellation);
        Assert.NotEqual("refs/remotes/origin/HEAD", File.ReadAllText(Path.Join(local.GitDirectory, "refs/remotes/origin/HEAD")).Replace("ref: ", "", StringComparison.Ordinal).Trim());
        Assert.NotNull(repository.FindReference("refs/remotes/origin/HEAD"));
    }

    /// <summary>
    /// Setting, options and local value, then the expected value. The value of a mirror is its own "HEAD". Compared with a recent Git, except
    /// for "fetch.followRemoteHEAD", that few versions know.
    /// </summary>
    [Theory]
    [InlineData("", "", "", "main")]
    [InlineData("", "", "other", "other")]
    [InlineData("", "", "missing", "missing")]
    [InlineData("", "", "detached", "detached")]
    [InlineData("", "branch", "", "")]
    [InlineData("", "norules", "", "")]
    [InlineData("", "untracked", "", "")]
    [InlineData("remote.origin.followRemoteHEAD=never", "", "", "")]
    [InlineData("remote.origin.followRemoteHEAD=warn", "", "", "main")]
    [InlineData("remote.origin.followRemoteHEAD=warn", "", "main", "main")]
    [InlineData("remote.origin.followRemoteHEAD=warn", "", "other", "other", true)]
    [InlineData("remote.origin.followRemoteHEAD=warn-if-not-main", "", "other", "other")]
    [InlineData("remote.origin.followRemoteHEAD=warn-if-not-other", "", "other", "other", true)]
    [InlineData("remote.origin.followRemoteHEAD=always", "", "other", "main")]
    [InlineData("remote.origin.followRemoteHEAD=always", "", "detached", "main")]
    [InlineData("fetch.followRemoteHEAD=never", "", "", "")]
    [InlineData("fetch.followRemoteHEAD=always", "", "other", "main")]
    [InlineData("fetch.followRemoteHEAD=warn", "", "other", "other", true)]
    [InlineData("fetch.followRemoteHEAD=never|remote.origin.followRemoteHEAD=create", "", "", "main")]
    [InlineData("", "mirror", "other", "main")]
    [InlineData("remote.origin.followRemoteHEAD=never", "mirror", "other", "other")]
    public async Task Current_branch_of_the_server_is_remembered_like_Git(
        string settings, string option, string local, string expected, bool isWarned = false)
    {
        var server = situation.Server;
        var name = Guid.NewGuid().ToString("N")[..8];
        var (theirs, ours) = (situation.Origin.Copy($"{name}-theirs"), situation.Origin.Copy($"{name}-ours"));
        var isMirror = option == "mirror";
        var (head, prefix) = isMirror ? ("HEAD", "refs/heads/") : ("refs/remotes/origin/HEAD", "refs/remotes/origin/");
        foreach (var repository in new[] { theirs, ours })
        {
            repository.Git("symbolic-ref", "--delete", "refs/remotes/origin/HEAD");

            // Some versions of Git do nothing more after a conflict with another reference.
            repository.Git("update-ref", "-d", "refs/remotes/origin/gone");
            repository.Git("update-ref", "-d", "refs/heads/gone");
            foreach (var setting in settings.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                repository.Git(["config", .. setting.Split('=')]);
            }

            if (isMirror)
            {
                repository.Git("config", "core.bare", "true");
                repository.Git("config", "remote.origin.mirror", "true");
                repository.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/heads/*");
            }
            else if (option == "norules")
            {
                repository.Git("config", "--unset-all", "remote.origin.fetch");
            }
            else if (option == "untracked")
            {
                repository.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/elsewhere/*");
                repository.Git("update-ref", "-d", "refs/remotes/origin/main");
            }

            if (local == "detached")
            {
                repository.Git("update-ref", "--no-deref", head, "refs/remotes/origin/main");
            }
            else if (local.Length > 0)
            {
                repository.Git("symbolic-ref", head, prefix + local);
            }
        }

        ours.Git("config", "remote.origin.url", server.Url);
        string[] branches = option == "branch" ? ["main"] : [];
        using (var repository = ours.Open())
        {
            var before = repository.FindReference(head)?.TargetId;
            var result = await server.Remote.FetchAsync(
                repository, new GitFetchOptions { RemoteName = "origin", Branches = branches.Length == 0 ? null : branches }, Cancellation);
            var update = result.Updates.SingleOrDefault(u => u.Name == head);
            Assert.Equal(
                isWarned ? GitReferenceUpdateStatus.Rejected
                    : local == expected ? null
                    : local.Length == 0 ? GitReferenceUpdateStatus.Created
                    : GitReferenceUpdateStatus.Updated,
                update?.Status);
            Assert.Equal(isWarned, update?.Reason?.Contains("'refs/heads/main'", StringComparison.Ordinal) == true);
            if (expected == "detached")
            {
                Assert.Equal(before, repository.FindReference(head)!.TargetId);
            }
            else
            {
                Assert.Equal(expected.Length == 0 ? null : prefix + expected, ReadTarget(ours));
            }
        }

        server.Repository.Environment["GIT_REFLOG_ACTION"] = "fetch origin";
        theirs.Git(["fetch", "origin", .. branches]);
        if (CreatesRemoteHead(server.Repository) && !settings.Contains("fetch.", StringComparison.Ordinal) && local != "missing")
        {
            Assert.Equal(ReadTarget(theirs), ReadTarget(ours));
            Assert.Equal(ReadLog(theirs), ReadLog(ours));
        }

        string? ReadTarget(LocalRepository repository) =>
            repository.Read(head) is { } content && content.StartsWith("ref: ", StringComparison.Ordinal) ? content[5..].TrimEnd() : null;

        // The dates differ.
        string[] ReadLog(LocalRepository repository) =>
            [.. (repository.Read("logs/" + head) ?? "").Split('\n').Select(l => l[..Math.Min(l.Length, l.IndexOf('>', StringComparison.Ordinal) + 1)] + l[(l.LastIndexOf('\t') + 1)..])];
    }

    [Fact]
    public async Task Problem_with_the_current_branch_of_the_server_is_reported()
    {
        var server = situation.Server;
        var local = situation.Origin.Copy("remote-head");
        local.Git("config", "remote.origin.url", server.Url);
        local.Git("symbolic-ref", "--delete", "refs/remotes/origin/HEAD");
        var path = Path.Join(Directory.CreateDirectory(Path.Join(local.GitDirectory, "refs", "remotes", "origin")).FullName, "HEAD.lock");
        await File.WriteAllTextAsync(path, "", Cancellation);
        using var repository = local.Open();
        using var remote = GitRemote.Open(repository, httpOptions: server.HttpOptions);
        var result = await remote.FetchAsync(repository, null, Cancellation);
        Assert.Equal(server.Resolve("main"), repository.FindReference("refs/remotes/origin/main")!.TargetId);
        var update = Assert.Single(result.Updates, u => u.Name == "refs/remotes/origin/HEAD");
        Assert.Equal(GitReferenceUpdateStatus.Rejected, update.Status);
        Assert.Contains("lock", update.Reason, StringComparison.Ordinal);
        File.Delete(path);

        foreach (var (key, value) in new[] { ("fetch.followRemoteHEAD", "warn-if-not-main"), ("remote.origin.followRemoteHEAD", "Always") })
        {
            local.Git("config", key, value);
            repository.Configuration!.Reload();
            Assert.False(remote.IsFetchSupported);
            var error = await Assert.ThrowsAsync<GitInvalidDataException>(() => remote.FetchAsync(repository, null, Cancellation));
            Assert.Contains(key, error.Message, StringComparison.OrdinalIgnoreCase);
        }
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

    /// <summary>Whether this version of Git creates "refs/remotes/origin/HEAD" during a fetch.</summary>
    private static bool CreatesRemoteHead(TestRepository git) =>
        Version.Parse(string.Join('.', git.Git("version").Split(' ')[2].Split('.').Take(2))) >= new Version(2, 48);

    /// <summary>Creates the reference if this version of Git did not do it.</summary>
    private static void AddRemoteHead(TestRepository git, LocalRepository local)
    {
        if (git.TryRun("-C", local.FullPath, "symbolic-ref", "-q", "refs/remotes/origin/HEAD").ExitCode != 0)
        {
            local.Git("symbolic-ref", "-m", "fetch", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        }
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
