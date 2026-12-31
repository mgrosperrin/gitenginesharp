using GitEngineSharp.Repositories;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Repositories;

public sealed class GitRepositoryTests : IDisposable
{
    private readonly TestRepository _git = new();
    private readonly RepositoryEnvironment _environment;

    public GitRepositoryTests()
    {
        var variables = new Dictionary<string, string>
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = Path.Join(_git.Root, "empty.config"),
        };
        _environment = RepositoryEnvironment.Read(variables.GetValueOrDefault) with { IsOwned = _ => true };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string GitDirectory => Path.Join(_git.Path, ".git");

    [Fact]
    public void Directory_stays_empty_if_the_last_step_of_the_creation_fails()
    {
        using var git = new TestRepository();
        var target = Directory.CreateDirectory(Path.Join(git.Root, "target")).FullName;
        var source = Directory.CreateDirectory(Path.Join(target, "source")).FullName;
        Directory.CreateDirectory(Path.Join(source, "objects", "pack"));
        File.WriteAllText(Path.Join(source, "HEAD"), "");

        Assert.Throws<UnauthorizedAccessException>(
            () => RepositoryCreator.MoveContent(source, target, () => throw new UnauthorizedAccessException()));
        Assert.Equal([source], Directory.GetFileSystemEntries(target));
        Assert.Equal(2, Directory.GetFileSystemEntries(source).Length);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Only_one_creation_succeeds(bool isBare, bool exists)
    {
        using var git = new TestRepository();
        for (var i = 0; i < 20; i++)
        {
            var path = Path.Join(git.Root, $"parent{i}", "new");
            if (exists)
            {
                Directory.CreateDirectory(path);
            }

            using var start = new Barrier(4);
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(n => Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    try
                    {
                        GitRepository.Create(path, new GitRepositoryCreationOptions { IsBare = isBare, FirstBranch = $"b{n}" }).Dispose();
                        return n;
                    }
                    catch (GitException)
                    {
                        return -1;
                    }
                },
                TestContext.Current.CancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)));
            Assert.InRange(results.Count(r => r >= 0), exists ? 0 : 1, 1);
            var directory = isBare ? path : Path.Join(path, ".git");
            if (results.Max() is >= 0 and var winner)
            {
                Assert.Equal($"ref: refs/heads/b{winner}\n", File.ReadAllText(Path.Join(directory, "HEAD")));
                Assert.Equal(["HEAD", "config", "description", "hooks", "info", "objects", "refs"], GetNames(directory));
            }

            Assert.DoesNotContain(GetNames(Path.GetDirectoryName(directory)!), n => n.StartsWith(".git-", StringComparison.Ordinal));
        }

        static string[] GetNames(string directory) =>
            [.. Directory.GetFileSystemEntries(directory).Select(e => Path.GetFileName(e)).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void Repository_of_Git_is_read()
    {
        Commit(3);
        _git.Git("tag", "-a", "-m", "m", "v1", "HEAD~1");
        _git.Git("gc", "-q");
        Commit(1);
        _git.Git("remote", "add", "origin", "git@example.com:a/b.git");
        using var repository = Open();

        Assert.Equal((_git.Path, GitDirectory), (repository.WorkingDirectory, repository.GitDirectory));
        Assert.Equal("git@example.com:a/b.git", repository.Configuration!.GetString("remote.origin.url"));
        Assert.Equal("refs/heads/main", repository.Head.SymbolicTarget.ToString());
        Assert.Equal(["HEAD", "refs/heads/main", "refs/tags/v1"], repository.GetReferences().Select(r => r.Name.ToString()));
        Assert.True(repository.IsHistorySupported);
        var tip = repository.Head.TargetId!.Value;
        Assert.Equal(_git.Git("rev-list", "HEAD").Split('\n'), repository.GetHistory(tip, null, Token).Select(c => c.Id.ToString()));
        var nearest = repository.FindNearestTag(tip, null, Token)!;
        Assert.Equal(("refs/tags/v1", 2), (nearest.Tag.Name.ToString(), nearest.Distance));
        Assert.False(repository.IsShallow);
    }

    [Fact]
    public void Memory_repository_has_no_directory()
    {
        using var repository = new GitRepository(GitHashAlgorithm.Sha1);
        Assert.Null(repository.Configuration);
        Assert.Null(repository.WorkingDirectory);
        Assert.Null(repository.GitDirectory);
        Assert.True(repository.IsHistorySupported);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, GitHashAlgorithm.Sha256)]
    public void Created_repository_is_opened(bool isBare, GitHashAlgorithm? algorithm)
    {
        var path = Path.Join(_git.Root, "parent", "new");
        var options = new GitRepositoryCreationOptions { IsBare = isBare, FirstBranch = "trunk", HashAlgorithm = algorithm };
        using var repository = GitRepository.Create(path, options, _environment);

        Assert.Equal(isBare ? null : path, repository.WorkingDirectory);
        Assert.Equal(algorithm ?? GitHashAlgorithm.Sha1, repository.HashAlgorithm);
        Assert.Equal(("refs/heads/trunk", null), (repository.Head.SymbolicTarget.ToString(), repository.Head.TargetId));
        Assert.Equal("refs/heads/trunk", _git.Git("-C", path, "symbolic-ref", "HEAD"));
        Assert.Throws<GitException>(() => GitRepository.Create(path, options, _environment));
    }

    [Fact]
    public void Repository_is_found_from_a_subdirectory()
    {
        var directory = Directory.CreateDirectory(Path.Join(_git.Path, "a", "b")).FullName;
        Assert.Equal(_git.Path, DiskRepository.Find(directory, _environment));
        var error = Assert.Throws<GitException>(() => GitRepository.Open(directory, null, _environment));
        Assert.Contains("no Git repository", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replaced_history_is_announced_then_refused(bool isGraft)
    {
        Commit(3);
        var tip = ObjectId.Parse(_git.Git("rev-parse", "HEAD"));
        if (isGraft)
        {
            File.WriteAllText(Path.Join(GitDirectory, "info", "grafts"), $"# comment\n\n{tip}\n");
        }
        else
        {
            _git.Git("replace", "HEAD~1", _git.Git("commit-tree", "-m", "other", "HEAD^{tree}"));
        }

        using (var repository = Open())
        {
            Assert.False(repository.IsHistorySupported);
            foreach (var read in new Action[]
            {
                () => repository.GetHistory(tip, null, Token),
                () => repository.CountHistory(tip, null, Token),
                () => repository.FindMergeBases(tip, tip, Token),
                () => repository.FindNearestTag(tip, null, Token),
            })
            {
                Assert.Equal(GitFeature.ReplacementReferences, Assert.Throws<GitFeatureNotSupportedException>(read).Feature);
            }

            // An object that is designated by its ID is given as it is.
            Assert.Equal(tip, repository.ReadCommit(tip, Token).Id);
        }

        using (var repository = Open(new GitRepositoryOptions { ReplacementReferences = GitUnsupportedFeatureBehavior.Ignore }))
        {
            Assert.True(repository.IsHistorySupported);
            Assert.Equal(3, repository.CountHistory(tip, null, Token));
        }

        // Without replacement references, Git uses the original objects. This does not concern the other mechanism.
        _git.Git("config", "core.useReplaceRefs", "false");
        Assert.Equal(isGraft ? "1" : "3", _git.Git("rev-list", "--count", "HEAD"));
        using (var repository = Open())
        {
            Assert.Equal(!isGraft, repository.IsHistorySupported);
        }
    }

    [Fact]
    public void Status_is_read()
    {
        Commit(1);
        File.WriteAllText(Path.Join(_git.Path, "new"), "");
        using (var repository = Open())
        {
            Assert.True(repository.IsStatusSupported);
            var status = repository.GetStatus(cancellationToken: Token);
            Assert.Equal(("new", GitFileStatus.Untracked), (Assert.Single(status.Entries).Path.ToString(), status.Entries[0].WorkingTreeStatus));
            Assert.True(repository.GetStatus(new GitStatusOptions { UntrackedFiles = GitUntrackedFilesMode.None }, Token).IsClean);
        }

        _git.Git("replace", "HEAD", _git.Git("commit-tree", "-m", "other", "HEAD^{tree}"));
        using (var repository = Open())
        {
            Assert.False(repository.IsStatusSupported);
            Assert.Equal(
                GitFeature.ReplacementReferences,
                Assert.Throws<GitFeatureNotSupportedException>(() => repository.GetStatus(cancellationToken: Token)).Feature);
        }

        using (var repository = Open(new GitRepositoryOptions { ReplacementReferences = GitUnsupportedFeatureBehavior.Ignore }))
        {
            Assert.True(repository.IsStatusSupported);
            Assert.Single(repository.GetStatus(cancellationToken: Token).Entries);
        }
    }

    [Fact]
    public void Status_needs_a_working_directory()
    {
        using var memory = new GitRepository(GitHashAlgorithm.Sha1);
        using var bare = GitRepository.Create(Path.Join(_git.Root, "bare"), new GitRepositoryCreationOptions { IsBare = true }, _environment);
        foreach (var repository in new[] { memory, bare })
        {
            Assert.False(repository.IsStatusSupported);
            Assert.Contains(
                "working directory", Assert.Throws<GitException>(() => repository.GetStatus(cancellationToken: Token)).Message, StringComparison.Ordinal);
        }
    }

    public void Dispose() => _git.Dispose();

    private GitRepository Open(GitRepositoryOptions? options = null) => GitRepository.Open(_git.Path, options, _environment);

    private void Commit(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _git.Git("commit", "-q", "--allow-empty", "-m", $"m{i}");
        }
    }
}
