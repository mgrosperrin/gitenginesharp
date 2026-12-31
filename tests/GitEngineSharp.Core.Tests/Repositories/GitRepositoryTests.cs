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
