using GitEngineSharp.Core.Tests.WorkingTree;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.Committing;

public sealed class IndexChangeSupportTests : IDisposable
{
    private readonly TestRepository _git = StatusSample.Create();

    public IndexChangeSupportTests()
    {
        File.WriteAllText(Path.Join(_git.Path, "a"), "one\n");
        _git.Git("add", "a");
        _git.Git("commit", "-q", "-m", "one");
        File.WriteAllText(Path.Join(_git.Path, "a"), "two\n");
        _git.Git("add", "a");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("pre-commit", true)]
    [InlineData("prepare-commit-msg", true)]
    [InlineData("commit-msg", true)]
    [InlineData("post-commit", true)]
    [InlineData("reference-transaction", true)]
    [InlineData("post-index-change", false)]
    public async Task Hook_is_an_error_or_ignored(string name, bool isAddSupported)
    {
        CreateHook(name);
        var ignore = new GitRepositoryOptions { Hooks = GitUnsupportedFeatureBehavior.Ignore };
        await CheckAsync(GitFeature.Hook, isAddSupported, isAddSupported, ignore);
    }

    [Fact]
    public async Task Hook_of_an_amendment_does_not_prevent_a_commit()
    {
        CreateHook("post-rewrite");
        using var repository = _git.OpenRepository();
        Assert.True(repository.IsCommitSupported);
        var amend = new GitCommitOptions { Amends = true };
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => repository.CommitAsync("m", amend, Token));
        await repository.CommitAsync("m", cancellationToken: Token);
    }

    [Fact]
    public async Task Signature_is_an_error_or_ignored()
    {
        _git.Git("config", "commit.gpgSign", "true");
        await CheckAsync(
            GitFeature.RequiredSignature, true, true, new GitRepositoryOptions { RequiredSignatures = GitUnsupportedFeatureBehavior.Ignore });
    }

    [Fact]
    public async Task Replacement_is_an_error_or_ignored()
    {
        _git.Git("replace", _git.Git("rev-parse", "HEAD"), _git.Git("commit-tree", "-m", "other", "HEAD^{tree}"));
        await CheckAsync(
            GitFeature.ReplacementReferences, true, false, new GitRepositoryOptions { ReplacementReferences = GitUnsupportedFeatureBehavior.Ignore });
    }

    [Fact]
    public async Task Encoding_other_than_UTF_8_is_an_error()
    {
        _git.Git("config", "i18n.commitEncoding", "ISO-8859-1");
        await CheckAsync(GitFeature.CommitSetting, true, true, null);
        _git.Git("config", "i18n.commitEncoding", "utf8");
        using var repository = _git.OpenRepository();
        Assert.True(repository.IsCommitSupported);
    }

    [Fact]
    public async Task Changes_set_aside_by_a_merge_are_an_error()
    {
        await File.WriteAllTextAsync(Path.Join(_git.Path, ".git", "MERGE_AUTOSTASH"), _git.Git("rev-parse", "HEAD") + "\n", Token);
        await CheckAsync(GitFeature.CommitSetting, true, true, null);
    }

    [Fact]
    public async Task Notes_to_copy_prevent_an_amendment()
    {
        _git.Git("config", "notes.rewriteRef", "refs/notes/*");
        using var repository = _git.OpenRepository();
        Assert.True(repository.IsCommitSupported);
        var error = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(
            () => repository.CommitAsync("m", new GitCommitOptions { Amends = true }, Token));
        Assert.Equal(GitFeature.CommitSetting, error.Feature);
    }

    [Fact]
    public async Task Split_index_is_an_error()
    {
        _git.Git("config", "core.splitIndex", "true");
        await CheckAsync(GitFeature.SplitIndex, false, false, null);
    }

    [Fact]
    public async Task Repository_without_working_directory_has_no_index()
    {
        using var repository = GitRepository.Create(Path.Join(_git.Root, "bare"), new GitRepositoryCreationOptions { IsBare = true });
        Assert.False(repository.IsAddSupported);
        Assert.False(repository.IsRemoveSupported);
        Assert.False(repository.IsCommitSupported);
        await Assert.ThrowsAsync<GitException>(() => repository.AddAllAsync(cancellationToken: Token));
        await Assert.ThrowsAsync<GitException>(() => repository.RemoveAsync(["a"], cancellationToken: Token));
        await Assert.ThrowsAsync<GitException>(() => repository.CommitAsync("m", cancellationToken: Token));
    }

    public void Dispose() => _git.Dispose();

    private void CreateHook(string name)
    {
        var path = Path.Join(_git.Path, ".git", "hooks", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Checks that nothing changes, then that the operations work if the feature can be ignored.</summary>
    private async Task CheckAsync(GitFeature feature, bool isAddSupported, bool isRemoveSupported, GitRepositoryOptions? ignore)
    {
        var before = Describe();
        await File.WriteAllTextAsync(Path.Join(_git.Path, "b"), "new\n", Token);
        using (var repository = _git.OpenRepository())
        {
            Assert.Equal((isAddSupported, isRemoveSupported, false), (repository.IsAddSupported, repository.IsRemoveSupported, repository.IsCommitSupported));
            await CheckErrorAsync(() => repository.CommitAsync("m", cancellationToken: Token));
            if (!isAddSupported)
            {
                await CheckErrorAsync(() => repository.AddAllAsync(cancellationToken: Token));
            }

            if (!isRemoveSupported)
            {
                await CheckErrorAsync(() => repository.RemoveAsync(["a"], new GitRemoveOptions { LosesChanges = true }, Token));
            }
        }

        Assert.Equal(before, Describe());
        if (ignore is not null)
        {
            using var repository = _git.OpenRepository(ignore);
            Assert.True(repository.IsAddSupported && repository.IsRemoveSupported && repository.IsCommitSupported);
            await repository.AddAllAsync(cancellationToken: Token);
            var commit = await repository.CommitAsync("m", cancellationToken: Token);
            Assert.Equal(commit.Id.ToString(), _git.Git("rev-parse", "HEAD"));
            await repository.RemoveAsync(["a"], cancellationToken: Token);
        }

        async Task CheckErrorAsync(Func<Task> operation) =>
            Assert.Equal(feature, (await Assert.ThrowsAsync<GitFeatureNotSupportedException>(operation)).Feature);
    }

    private string Describe()
    {
        // The setting itself must not make Git change the index.
        var index = Convert.ToHexString(File.ReadAllBytes(Path.Join(_git.Path, ".git", "index")));
        return $"{index} {File.ReadAllText(Path.Join(_git.Path, "a"))} {_git.Git("for-each-ref")} {_git.Git("count-objects")}";
    }
}
