using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Tests;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>Creates and deletes branches and tags, and compares the result with that of Git.</summary>
public sealed class LocalReferenceTests
{
    private static CancellationToken Token => CheckoutSample.Token;

    [Fact]
    public async Task Branches_are_those_of_Git()
    {
        using var git = CheckoutSample.Create();
        Assert.NotNull(await CompareAsync(r => r.CreateBranch("a"), "branch", "a"));
        var first = git.Commit(("a", "1"));
        var second = git.Commit(("a", "2"));
        Assert.Null(await CompareAsync(r => r.CreateBranch("a"), "branch", "a"));
        Assert.NotNull(await CompareAsync(r => r.CreateBranch("a"), "branch", "a"));
        Assert.NotNull(await CompareAsync(r => r.CreateBranch("a/b"), "branch", "a/b"));
        Assert.Null(await CompareAsync(r => r.CreateBranch("old", first), "branch", "old", first.ToString()));
        git.Git("config", "branch.autoSetupMerge", "always");
        Assert.Null(await CompareAsync(r => r.CreateBranch("following"), "branch", "following"));
        git.Git("config", "branch.following.x", "y");
        git.Git("config", "branch.following.sub.x", "y");

        // Not merged into the current branch, then into the upstream one.
        git.Git("switch", "-q", "old");
        Assert.NotNull(await CompareAsync(r => r.DeleteBranch("a"), "branch", "-d", "a"));
        Assert.Null(await CompareAsync(r => r.DeleteBranch("a", isForced: true), "branch", "-D", "a"));
        Assert.Null(await CompareAsync(r => r.DeleteBranch("following"), "branch", "-d", "following"));
        Assert.NotNull(await CompareAsync(r => r.DeleteBranch("old", isForced: true), "branch", "-D", "old"));
        Assert.NotNull(await CompareAsync(r => r.DeleteBranch("missing"), "branch", "-d", "missing"));
        Assert.Equal(second, git.Resolve("main"));

        git.Git("worktree", "add", "-q", "../linked", "main");
        Assert.NotNull(await CompareAsync(r => r.DeleteBranch("main", isForced: true), "branch", "-D", "main"));

        Task<GitException?> CompareAsync(Action<GitRepository> operation, params string[] arguments) => git.CompareWithGitAsync(
            r =>
            {
                operation(r);
                return Task.CompletedTask;
            },
            arguments);
    }

    [Fact]
    public async Task Error_says_that_a_branch_was_changed_without_its_settings()
    {
        using var git = CheckoutSample.Create();
        git.Commit(("a", "1"));
        git.Git("config", "branch.autoSetupMerge", "always");
        git.Git("config", "branch.old.description", "x");
        git.Git("branch", "--no-track", "old");
        await File.WriteAllTextAsync(Path.Join(git.Path, ".git", "config.lock"), "", Token);
        using var repository = git.OpenRepository();
        Assert.Contains("'refs/heads/a' was created", Assert.Throws<GitException>(() => repository.CreateBranch("a", cancellationToken: Token)).Message, StringComparison.Ordinal);
        Assert.Contains("'refs/heads/old' was deleted", Assert.Throws<GitException>(() => repository.DeleteBranch("old", cancellationToken: Token)).Message, StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<GitException>(() => repository.SwitchAsync("b", new GitSwitchOptions { CreatesBranch = true }, Token));
        Assert.Contains("'refs/heads/b' was created", error.Message, StringComparison.Ordinal);
        Assert.Equal("refs/heads/b", git.Git("symbolic-ref", "HEAD"));
    }

    [Fact]
    public async Task Tags_are_those_of_Git()
    {
        using var git = CheckoutSample.Create();
        var id = git.Commit(("a", "1"));
        git.Git("tag", "-a", "-m", "m", "annotated");
        var tag = git.Resolve("annotated");
        Assert.Null(await CompareAsync(r => r.CreateTag("v1", id), "tag", "v1"));
        Assert.Null(await CompareAsync(r => r.CreateTag("v2", tag), "tag", "v2", "annotated"));
        Assert.NotNull(await CompareAsync(r => r.CreateTag("v1", tag), "tag", "v1", "annotated"));
        Assert.NotNull(await CompareAsync(r => r.CreateTag("v3", ObjectId.Parse(new string('1', 40))), "tag", "v3", new string('1', 40)));
        Assert.Null(await CompareAsync(r => r.DeleteTag("v1"), "tag", "-d", "v1"));
        Assert.NotNull(await CompareAsync(r => r.DeleteTag("v1"), "tag", "-d", "v1"));
        using var repository = git.OpenRepository();
        Assert.Throws<ArgumentException>(() => repository.CreateTag("-a", id, Token));
        Assert.Throws<ArgumentException>(() => repository.CreateBranch("HEAD", id, Token));

        Task<GitException?> CompareAsync(Action<GitRepository> operation, params string[] arguments) => git.CompareWithGitAsync(
            r =>
            {
                operation(r);
                return Task.CompletedTask;
            },
            arguments);
    }
}
