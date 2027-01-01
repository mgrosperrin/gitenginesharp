using System.Text;
using GitEngineSharp.Core.Tests.Staging;
using GitEngineSharp.Staging;
using GitEngineSharp.Tests;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp.Core.Tests.WorkingTree;

/// <summary>Switches, resets and restores in chosen situations. The usual ones are in <see cref="CheckoutRandomTests"/>.</summary>
public sealed class CheckoutTests
{
    private static readonly GitSwitchOptions Creation = new() { CreatesBranch = true };
    private static readonly GitSwitchOptions Discard = new() { DiscardsChanges = true };

    private static CancellationToken Token => CheckoutSample.Token;

    [Fact]
    public async Task Branch_can_be_created_from_any_state()
    {
        using var git = CheckoutSample.Create();
        Assert.Null(await git.CompareWithGitAsync(r => r.SwitchAsync("unborn", Creation, Token), "switch", "-c", "unborn"));
        var first = git.Commit(("a", "1"));
        var second = git.Commit(("a", "2"));

        // A change that prevents nothing, since the commit stays the same.
        git.WriteFile("a", "3");
        git.Git("config", "branch.autoSetupMerge", "always");
        git.Git("config", "branch.autoSetupRebase", "local");
        Assert.Null(await git.CompareWithGitAsync(r => r.SwitchAsync("new", Creation, Token), "switch", "-c", "new"));
        git.Git("config", "branch.autoSetupMerge", "inherit");
        Assert.Null(await git.CompareWithGitAsync(r => r.SwitchAsync("other", Creation, Token), "switch", "-c", "other"));
        Assert.NotNull(await git.CompareWithGitAsync(r => r.SwitchAsync("new", Creation, Token), "switch", "-c", "new"));
        Assert.NotNull(await git.CompareWithGitAsync(r => r.SwitchAsync("missing", null, Token), "switch", "missing"));
        Assert.NotNull(await git.CompareWithGitAsync(r => r.SwitchToCommitAsync(first, false, Token), "switch", "--detach", first.ToString()));
        Assert.Null(await git.CompareWithGitAsync(r => r.SwitchToCommitAsync(first, true, Token), "switch", "-f", "--detach", first.ToString()));
        Assert.Null(await git.CompareWithGitAsync(r => r.SwitchToCommitAsync(first, false, Token), "switch", "--detach", first.ToString()));
        Assert.Null(await git.CompareWithGitAsync(
            r => r.SwitchAsync("last", Creation with { StartPoint = second }, Token), "switch", "-c", "last", second.ToString()));

        using var repository = git.OpenRepository();
        await Assert.ThrowsAsync<ArgumentException>(() => repository.SwitchAsync("-a", Creation, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.SwitchAsync("a..b", null, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.SwitchAsync("new", new GitSwitchOptions { StartPoint = first }, Token));
        await git.AssertRefusedAsync<GitObjectNotFoundException>(() => repository.SwitchToCommitAsync(ObjectId.Parse(new string('1', 40)), false, Token));
        await git.AssertRefusedAsync<GitException>(() => repository.SwitchToCommitAsync(git.Resolve("HEAD^{tree}"), false, Token));
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("rebase")]
    [InlineData("stash")]
    public async Task Operation_in_progress_is_handled_as_by_Git(string operation)
    {
        using var git = CheckoutSample.Create();
        var first = git.Commit(("a", "1\n"), ("b", "1\n"));
        git.Git("branch", "other");
        var last = git.Commit(("a", "2\n"));
        git.Git("switch", "-q", "other");
        git.Commit(("a", "3\n"));
        switch (operation)
        {
            case "merge":
                git.TryRun("merge", "main");
                break;
            case "cherry-pick":
                git.TryRun("cherry-pick", "main");
                break;
            case "revert":
                git.Commit(("a", "4\n"));
                git.TryRun("revert", "--no-edit", "HEAD~");
                break;
            case "rebase":
                git.TryRun("rebase", "main");
                break;
            default:
                git.WriteFile("a", "5\n");
                git.Git("stash");
                git.Commit(("a", "6\n"));
                git.TryRun("stash", "pop");
                break;
        }

        Assert.NotEqual("", git.Git("ls-files", "-u"));
        var hash = last.ToString();
        Assert.NotNull(await git.CompareWithGitAsync(r => r.SwitchAsync("main", null, Token), "switch", "main"));
        var error = await git.CompareWithGitAsync(r => r.SwitchAsync("main", Discard, Token), "switch", "-f", "main");
        Assert.Equal(operation == "stash", error is null);
        if (error is null)
        {
            return;
        }

        Assert.NotNull(await git.CompareWithGitAsync(r => r.ResetAsync(last, GitResetMode.Soft, Token), "reset", "--soft", hash));
        Assert.NotNull(await git.CompareWithGitAsync(r => r.ResetAsync(last, GitResetMode.Keep, Token), "reset", "--keep", hash));
        Assert.NotNull(await git.CompareWithGitAsync(r => r.RestoreAsync(["a"], null, Token), "restore", "a"));
        Assert.Null(await git.CompareWithGitAsync(
            r => r.RestoreAsync(["a"], new GitRestoreOptions { SourceId = first }, Token), "restore", $"--source={first}", "a"));

        CheckoutSample.Copy(git.Path, Path.Join(git.Root, "saved"));
        Assert.Null(await git.CompareWithGitAsync(r => r.ResetAsync(last, GitResetMode.Mixed, Token), "reset", "-q", "--mixed", hash));
        Assert.NotEqual("", git.Git("ls-files", "--resolve-undo"));
        Directory.Move(git.Path, Path.Join(git.Root, "old"));
        Directory.Move(Path.Join(git.Root, "saved"), git.Path);
        Assert.Null(await git.CompareWithGitAsync(r => r.ResetAsync(last, GitResetMode.Hard, Token), "reset", "-q", "--hard", hash));
    }

    [Fact]
    public async Task Changes_set_aside_by_a_merge_are_not_lost()
    {
        using var git = CheckoutSample.Create();
        var id = git.Commit(("a", "1"));
        File.WriteAllText(Path.Join(git.Path, ".git", "MERGE_AUTOSTASH"), id + "\n");
        using var repository = git.OpenRepository();
        await git.AssertRefusedAsync<GitException>(() => repository.ResetAsync(id, GitResetMode.Hard, Token));
    }

    [Fact]
    public async Task Files_that_would_be_lost_are_listed()
    {
        using var git = CheckoutSample.Create();
        git.Commit(("a", "1"), ("dir/b", "1"), ("kept", "1"));
        git.Git("switch", "-q", "-c", "other");
        git.Commit(("a", "2"), ("dir/b", null), ("new", "2"), ("sub", "2"), ("place/x", "2"));
        git.Git("switch", "-q", "main");
        git.WriteFile("a", "changed");
        git.WriteFile("dir/b", "changed");
        git.WriteFile("kept", "changed");
        git.WriteFile("new", "untracked");
        git.WriteFile("place", "untracked");
        git.WriteFile("sub/c", "untracked");
        git.WriteFile("sub/d/e", "untracked");
        using var repository = git.OpenRepository();
        var error = await git.AssertRefusedAsync<GitCheckoutConflictException>(() => repository.SwitchAsync("other", null, Token));
        Assert.Equal(["a", "dir/b"], error.ModifiedFiles);
        Assert.Equal(["new", "place", "sub/c", "sub/d/e"], error.UntrackedFiles);
        Assert.Contains("'dir/b'", error.Message, StringComparison.Ordinal);

        Assert.Empty((await repository.SwitchAsync("other", Discard, Token)).Warnings);
        Assert.Equal("", git.Git("status", "--porcelain"));
        Assert.Equal("1", File.ReadAllText(Path.Join(git.Path, "kept")));
    }

    [Fact]
    public async Task Repository_in_the_way_is_protected_even_if_it_is_ignored()
    {
        using var git = CheckoutSample.Create();
        git.Commit((".gitignore", "sub\n"));
        git.Git("switch", "-q", "-c", "other");
        git.WriteFile("sub", "a file");
        git.Git("add", "-f", "sub");
        git.Git("commit", "-q", "-m", "m");
        git.Git("switch", "-q", "main");
        git.Git("init", "-q", "sub/inner");
        using var repository = git.OpenRepository();
        var error = await git.AssertRefusedAsync<GitCheckoutConflictException>(() => repository.SwitchAsync("other", null, Token));
        Assert.Equal(["sub/inner/"], error.UntrackedFiles);
        await repository.SwitchAsync("other", Discard, Token);
        Assert.Equal("a file", File.ReadAllText(Path.Join(git.Path, "sub")));
    }

    [Fact]
    public async Task Submodule_has_only_an_empty_directory()
    {
        using var git = CheckoutSample.Create();
        var id = git.Commit(("a", "1"));
        git.Git("switch", "-q", "-c", "other");
        git.Git("update-index", "--add", "--cacheinfo", $"160000,{id},modules/sub");
        git.Git("commit", "-q", "-m", "m");
        git.Git("switch", "-q", "main");

        Assert.Null(await git.CompareWithGitAsync(r => r.SwitchAsync("other", null, Token), "switch", "other"));
        Assert.True(Directory.Exists(Path.Join(git.Path, "modules", "sub")));
        Assert.Null(await git.CompareWithGitAsync(r => r.SwitchAsync("main", null, Token), "switch", "main"));
        Assert.False(Directory.Exists(Path.Join(git.Path, "modules")));

        await git.CompareWithGitAsync(r => r.SwitchAsync("other", null, Token), "switch", "other");
        git.WriteFile("modules/sub/file", "1");
        using (var repository = git.OpenRepository())
        {
            Assert.Contains("modules/sub", Assert.Single((await repository.SwitchAsync("main", null, Token)).Warnings), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Join(git.Path, "modules", "sub", "file")));
        }

        git.Git("config", "submodule.recurse", "true");
        using var recursive = git.OpenRepository();
        Assert.True(recursive.IsSwitchSupported);
        var error = await git.AssertRefusedAsync<GitFeatureNotSupportedException>(() => recursive.SwitchAsync("other", null, Token));
        Assert.Equal(GitFeature.Submodule, error.Feature);
    }

    [Theory]
    [InlineData("filter=lfs", GitFeature.Lfs)]
    [InlineData("filter=custom", GitFeature.ExternalFilter)]
    public async Task Filter_is_refused_or_ignored(string attribute, GitFeature feature)
    {
        using var git = CheckoutSample.Create();
        git.Commit(("a", "1"));
        git.Git("switch", "-q", "-c", "other");
        git.Commit((".gitattributes", $"*.bin {attribute}\n"), ("x.bin", "content"));
        git.Git("switch", "-q", "main");
        git.Git("config", "filter.custom.smudge", "false");
        using (var repository = git.OpenRepository())
        {
            Assert.True(repository.IsSwitchSupported);
            var id = git.Resolve("other");
            foreach (var operation in new Func<Task>[]
            {
                () => repository.SwitchAsync("other", null, Token), () => repository.SwitchToCommitAsync(id, true, Token),
                () => repository.ResetAsync(id, GitResetMode.Hard, Token), () => repository.ResetAsync(id, GitResetMode.Keep, Token),
                () => repository.RestoreAsync(["."], new GitRestoreOptions { SourceId = id }, Token),
            })
            {
                Assert.Equal(feature, (await git.AssertRefusedAsync<GitFeatureNotSupportedException>(operation)).Feature);
            }
        }

        var options = new GitRepositoryOptions { Lfs = GitUnsupportedFeatureBehavior.Ignore, ExternalFilters = GitUnsupportedFeatureBehavior.Ignore };
        using var tolerant = git.OpenRepository(options);
        await tolerant.SwitchAsync("other", null, Token);
        Assert.Equal("content", File.ReadAllText(Path.Join(git.Path, "x.bin")));
    }

    [Theory]
    [InlineData("post-index-change", true, true, true, false)]
    [InlineData("reference-transaction", true, true, false, true)]
    [InlineData("post-checkout", true, false, true, false)]
    public async Task Hook_is_refused_or_ignored(string hook, bool isForSwitch, bool isForReset, bool isForRestore, bool isForReferences)
    {
        using var git = CheckoutSample.Create();
        var id = git.Commit(("a", "1"));
        git.Git("branch", "other");
        var path = Path.Join(git.Path, ".git", "hooks", hook);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\necho x > ../hook-was-run\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        foreach (var isIgnored in new[] { false, true })
        {
            using var repository = git.OpenRepository(new GitRepositoryOptions { Hooks = isIgnored ? GitUnsupportedFeatureBehavior.Ignore : GitUnsupportedFeatureBehavior.Error });
            await CheckAsync(isForSwitch, repository.IsSwitchSupported, () => repository.SwitchAsync("other", null, Token));
            await CheckAsync(isForSwitch, repository.IsSwitchSupported, () => repository.SwitchToCommitAsync(id, false, Token));
            await CheckAsync(isForReset, repository.IsResetSupported, () => repository.ResetAsync(id, GitResetMode.Soft, Token));
            await CheckAsync(isForRestore, repository.IsRestoreSupported, () => repository.RestoreAsync(["a"], null, Token));
            var name = isIgnored ? "ignored" : "new";
            await CheckAsync(isForReferences, repository.IsReferenceChangeSupported, () => Run(() => repository.CreateBranch(name, id, Token)));
            await CheckAsync(isForReferences, repository.IsReferenceChangeSupported, () => Run(() => repository.CreateTag(name, id, Token)));
            await CheckAsync(isForReferences, repository.IsReferenceChangeSupported, () => Run(() => repository.DeleteBranch(isForReferences && !isIgnored ? "other" : name, false, Token)));
            await CheckAsync(isForReferences, repository.IsReferenceChangeSupported, () => Run(() => repository.DeleteTag(name, Token)));

            async Task CheckAsync(bool isConcerned, bool isSupported, Func<Task> operation)
            {
                Assert.Equal(!isConcerned || isIgnored, isSupported);
                if (isSupported)
                {
                    await operation();
                }
                else
                {
                    Assert.Equal(GitFeature.Hook, (await git.AssertRefusedAsync<GitFeatureNotSupportedException>(operation)).Feature);
                }
            }
        }

        Assert.False(File.Exists(Path.Join(git.Root, "hook-was-run")));

        static Task Run(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("core.sparseCheckout", GitFeature.SparseCheckout)]
    [InlineData("core.splitIndex", GitFeature.SplitIndex)]
    public async Task Setting_that_changes_the_index_is_refused(string key, GitFeature feature)
    {
        using var git = CheckoutSample.Create();
        var id = git.Commit(("a", "1"));
        git.Git("config", key, "true");
        using var repository = git.OpenRepository();
        Assert.False(repository.IsSwitchSupported || repository.IsResetSupported || repository.IsRestoreSupported);
        Assert.Equal(feature, (await git.AssertRefusedAsync<GitFeatureNotSupportedException>(() => repository.SwitchAsync("main", null, Token))).Feature);
        Assert.Equal(feature, (await git.AssertRefusedAsync<GitFeatureNotSupportedException>(() => repository.ResetAsync(id, GitResetMode.Mixed, Token))).Feature);
        Assert.Equal(feature, (await git.AssertRefusedAsync<GitFeatureNotSupportedException>(() => repository.RestoreAsync(["a"], null, Token))).Feature);
    }

    [Fact]
    public async Task File_that_the_user_has_excluded_is_never_changed()
    {
        using var git = CheckoutSample.Create();
        var first = git.Commit(("a", "1"), ("b", "1"));
        git.Git("branch", "same");
        var second = git.Commit(("a", "2"));
        git.Commit(("b", "2"));
        git.Git("update-index", "--skip-worktree", "a");
        File.Delete(Path.Join(git.Path, "a"));
        using var repository = git.OpenRepository();
        foreach (var mode in new[] { GitResetMode.Mixed, GitResetMode.Hard, GitResetMode.Keep })
        {
            var error = await git.AssertRefusedAsync<GitFeatureNotSupportedException>(() => repository.ResetAsync(first, mode, Token));
            Assert.Equal(GitFeature.SparseCheckout, error.Feature);
        }

        Assert.Null(await git.CompareWithGitAsync(r => r.ResetAsync(second, GitResetMode.Hard, Token), "reset", "-q", "--hard", second.ToString()));
        Assert.False(File.Exists(Path.Join(git.Path, "a")));
    }

    [Fact]
    public async Task Repository_without_working_directory_is_refused()
    {
        using var git = CheckoutSample.Create();
        var id = git.Commit(("a", "1"));
        git.Git("clone", "-q", "--bare", ".", "../bare");
        using var bare = CheckoutSample.OpenRepository(Path.Join(git.Root, "bare"), git.Root);
        using var memory = new GitRepository(GitHashAlgorithm.Sha1);
        foreach (var repository in new[] { bare, memory })
        {
            Assert.False(repository.IsSwitchSupported || repository.IsResetSupported || repository.IsRestoreSupported);
            Assert.True(repository.IsReferenceChangeSupported);
            await Assert.ThrowsAsync<GitException>(() => repository.SwitchAsync("main", null, Token));
            await Assert.ThrowsAsync<GitException>(() => repository.ResetAsync(id, GitResetMode.Soft, Token));
            await Assert.ThrowsAsync<GitException>(() => repository.RestoreAsync(["a"], null, Token));
        }
    }

    [Fact]
    public async Task Branch_of_another_worktree_is_refused()
    {
        using var git = CheckoutSample.Create();
        git.Commit(("a", "1"));
        git.Git("worktree", "add", "-q", "-b", "other", "../linked");
        Assert.NotNull(await git.CompareWithGitAsync(r => r.SwitchAsync("other", null, Token), "switch", "other"));

        using var linked = CheckoutSample.OpenRepository(Path.Join(git.Root, "linked"), git.Root);
        await Assert.ThrowsAsync<GitException>(() => linked.SwitchAsync("main", null, Token));
        await linked.SwitchAsync("third", Creation, Token);
        Assert.Equal("refs/heads/third", git.Git("-C", "../linked", "symbolic-ref", "HEAD"));
        Assert.Equal("refs/heads/main", git.Git("symbolic-ref", "HEAD"));
    }

    [Fact]
    public async Task Restore_refuses_what_designates_nothing()
    {
        using var git = CheckoutSample.Create();
        await git.CompareWithGitAsync(r => r.RestoreAsync(["."], new GitRestoreOptions { RestoresIndex = true }, Token), "restore", "--staged", "--worktree", ".");
        git.Commit(("a", "1"), ("dir/b", "1"));
        git.WriteFile("a", "2");
        git.WriteFile("new", "2");
        Assert.NotNull(await git.CompareWithGitAsync(r => r.RestoreAsync(["a", "new"], null, Token), "restore", "a", "new"));
        Assert.NotNull(await git.CompareWithGitAsync(r => r.RestoreAsync(["a/"], null, Token), "restore", "a/"));
        Assert.Null(await git.CompareWithGitAsync(r => r.RestoreAsync(["dir/", "dir", "dir/b", "a"], null, Token), "restore", "dir/", "dir", "dir/b", "a"));

        git.Git("add", "-N", "new");
        using var repository = git.OpenRepository();
        await git.AssertRefusedAsync<GitException>(() => repository.RestoreAsync(["new"], null, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.RestoreAsync([], null, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.RestoreAsync(["../a"], null, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => repository.RestoreAsync(["a"], new GitRestoreOptions { RestoresFiles = false }, Token));
    }

    [Fact]
    public async Task Nothing_changes_if_the_index_is_locked_or_the_operation_is_canceled()
    {
        using var git = CheckoutSample.Create();
        var first = git.Commit(("a", "1"));
        git.Commit(("a", "2"));
        using var repository = git.OpenRepository();
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.ResetAsync(first, GitResetMode.Hard, source.Token));

        var before = git.Describe();
        File.WriteAllText(Path.Join(git.Path, ".git", "index.lock"), "");
        await Assert.ThrowsAsync<GitLockedException>(() => repository.ResetAsync(first, GitResetMode.Hard, Token));
        File.Delete(Path.Join(git.Path, ".git", "index.lock"));

        File.WriteAllText(Path.Join(git.Path, ".git", "HEAD.lock"), "");
        await Assert.ThrowsAsync<GitLockedException>(() => repository.ResetAsync(first, GitResetMode.Hard, Token));
        File.Delete(Path.Join(git.Path, ".git", "HEAD.lock"));
        Assert.Equal(before, git.Describe());
    }

    [Fact]
    public void What_appears_after_the_checks_is_not_replaced()
    {
        using var git = CheckoutSample.Create();
        var first = git.Commit(("a", "1"));
        var second = git.Commit(("new", "2"), ("dir/new", "2"), ("dir/sub/new", "2"));
        git.Git("reset", "-q", "--hard", first.ToString());
        foreach (var (path, content) in new[] { ("new", "mine"), ("dir", "mine"), ("dir/sub", "mine") })
        {
            using var repository = git.OpenRepository();
            using var index = IndexFile.Create(repository.Disk!).Lock(Token);
            var plan = new TreeCheckout(repository, index.Index).PlanUpdate(
                repository.ReadCommit(first, Token).TreeId, repository.ReadCommit(second, Token).TreeId, keepsStaged: true, Token);
            git.WriteFile(path, content);
            Assert.Throws<IOException>(() => new WorkingTreeWriter(git.Path).Apply(plan, Token));
            Assert.Equal(content, File.ReadAllText(Path.Join(git.Path, path)));
            git.Git("clean", "-q", "-f", "-d");
        }
    }

    [Fact]
    public async Task Text_that_cannot_be_converted_gives_a_warning()
    {
        using var git = CheckoutSample.Create();
        var first = git.Commit(("a", "\u20ac"));
        git.WriteFile(".gitattributes", "a working-tree-encoding=ISO-8859-1\n");
        git.Git("add", ".gitattributes");
        git.Git("commit", "-q", "-m", "m");
        File.Delete(Path.Join(git.Path, "a"));
        using var repository = git.OpenRepository();
        Assert.Contains("'a'", Assert.Single((await repository.ResetAsync(git.Resolve("HEAD"), GitResetMode.Hard, Token)).Warnings), StringComparison.Ordinal);
        File.Delete(Path.Join(git.Path, "a"));
        Assert.Empty((await repository.ResetAsync(first, GitResetMode.Hard, Token)).Warnings);
        Assert.Equal("\u20ac", File.ReadAllText(Path.Join(git.Path, "a")));
    }

    [Fact]
    public async Task Keyword_is_expanded_as_by_checkout()
    {
        using var git = CheckoutSample.Create();
        string[] parts = ["$", "$Id$", "$Id", "$I", "Id", ":", ": ", " ", "\n", "a", "\t", "\r", "\0", "$Id: x y $", "$Id: x $"];
        var random = new Random(1);
        git.WriteFile(".gitattributes", "* ident\n.gitattributes -ident\n*.crlf eol=crlf\n");
        for (var i = 0; i < 400; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 8)).Select(_ => parts[random.Next(parts.Length)]));

            // Git 2.43 loses the start of what looks like a keyword.
            for (var start = 0; (start = text.IndexOf("$Id", start, StringComparison.Ordinal)) >= 0; start += 3)
            {
                if (start + 3 < text.Length && text[start + 3] is not ('$' or ':' or '\n'))
                {
                    text = text.Insert(start + 3, "\n");
                }
            }

            git.WriteFile(i % 4 == 0 ? $"{i}.crlf" : $"{i}", text);
        }

        git.Git("-c", "core.safecrlf=false", "add", "-A");
        git.Git("commit", "-q", "-m", "m");
        foreach (var file in Directory.GetFiles(git.Path))
        {
            File.Delete(file);
        }

        Assert.Null(await git.CompareWithGitAsync(r => r.ResetAsync(git.Resolve("HEAD"), GitResetMode.Hard, Token), "reset", "-q", "--hard", git.Git("rev-parse", "HEAD")));
    }

    [Fact]
    public async Task First_files_are_those_of_a_clone()
    {
        using var git = CheckoutSample.Create();
        git.Commit((".gitattributes", "*.txt eol=crlf\n"), ("a.txt", "1\n"), ("dir/b", "2\n"));
        git.Git("clone", "-q", "--no-checkout", ".", "../clone");
        var path = Path.Join(git.Root, "clone");
        using var clone = CheckoutSample.OpenRepository(path, git.Root);
        await clone.SwitchAsync("main", null, Token);
        Assert.Equal(CheckoutSample.DescribeFiles(git.Path).Replace("310A", "310D0A", StringComparison.Ordinal), CheckoutSample.DescribeFiles(path));
        Assert.Equal("", git.Git("-C", path, "status", "--porcelain"));
        Assert.DoesNotContain("size: 0", git.Git("-C", path, "ls-files", "--debug"), StringComparison.Ordinal);
        Assert.Equal("2\n", Encoding.UTF8.GetString(File.ReadAllBytes(Path.Join(path, "dir", "b"))));
    }
}
