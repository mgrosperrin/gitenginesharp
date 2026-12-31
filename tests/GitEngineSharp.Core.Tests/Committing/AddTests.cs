using System.Text;
using GitEngineSharp.Core.Tests.WorkingTree;

namespace GitEngineSharp.Core.Tests.Committing;

public sealed class AddTests : IDisposable
{
    private readonly TwinRepositories _twin = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Files_directories_and_deletions_are_added_like_Git()
    {
        _twin.Write("a", "one\n");
        _twin.Write("dir/b", "two\n");
        _twin.Write("dir/deep/c", "");
        _twin.Write("other/d", "three\n");
        Assert.True(await _twin.AddAsync(null, "a", "dir/"));
        Assert.True(await _twin.CommitAsync("one"));

        _twin.Change("dir/b", File.Delete);
        _twin.Change("a", File.Delete);
        _twin.Change("a/file", p => File.WriteAllText(p, "a is now a directory\n"));
        _twin.Change("empty/x", _ => { });
        Assert.True(await _twin.AddAsync(null, "dir", "a", "empty"));
        Assert.True(await _twin.AddAsync(null));
        Assert.True(await _twin.CommitAsync("two"));
        Assert.Empty(_twin.Mine.Git("status", "--porcelain"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("a", "missing")]
    [InlineData("x.log")]
    [InlineData("ignored")]
    [InlineData("a", "ignored/file")]
    public async Task Missing_or_ignored_path_is_refused_without_any_change(params string[] paths)
    {
        _twin.Write(".gitignore", "*.log\nignored/\n");
        _twin.Write("a", "one\n");
        _twin.Write("x.log", "log\n");
        _twin.Write("ignored/file", "file\n");
        _twin.Git("add", ".gitignore");

        Assert.False(await _twin.AddAsync(null, paths));
        var error = await Assert.ThrowsAsync<GitException>(() => _twin.Repository.AddAsync(paths.Select(p => (GitPath)p), cancellationToken: Token));
        Assert.Contains($"'{paths[^1]}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(".gitignore", _twin.Mine.Git("ls-files"));
    }

    [Fact]
    public async Task Ignored_file_is_added_if_asked_or_already_tracked()
    {
        _twin.Write(".gitignore", "*.log\nignored/\n");
        _twin.Write("x.log", "log\n");
        _twin.Write("ignored/file", "file\n");
        var force = new GitAddOptions { IncludesIgnoredFiles = true };
        Assert.True(await _twin.AddAsync(force, "x.log", "ignored"));
        _twin.Write("x.log", "longer\n");
        _twin.Write("ignored/file", "longer\n");
        _twin.Write("ignored/other", "other\n");
        Assert.True(await _twin.AddAsync(null, "x.log"));
        Assert.True(await _twin.AddAsync(null, "ignored/file"));
        Assert.True(await _twin.AddAsync(null));
        Assert.True(await _twin.AddAsync(force));
        Assert.Contains("ignored/other", _twin.Mine.Git("ls-files"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/a")]
    [InlineData("../a")]
    [InlineData("dir/../a")]
    [InlineData("dir//a")]
    [InlineData(".")]
    [InlineData(".git/config")]
    [InlineData("dir/.GIT/x")]
    [InlineData("git~1")]
    public async Task Invalid_path_is_refused(string path)
    {
        _twin.Write("a", "one\n");
        await Assert.ThrowsAsync<ArgumentException>(() => _twin.Repository.AddAsync(["a", path], cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _twin.Repository.RemoveAsync(["a", path], cancellationToken: Token));
        Assert.Empty(_twin.Mine.Git("ls-files"));
    }

    [Fact]
    public async Task Path_is_not_a_pattern()
    {
        _twin.Write("a", "one\n");
        Assert.False(await _twin.AddAsync(null, "?"));
        Assert.False(await _twin.AddAsync(null, ":/"));
    }

    [Fact]
    public async Task Symbolic_links_and_modes_are_stored()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _twin.Write("dir/file", "one\n");
        _twin.Write("run", "#!\n");
        _twin.SetExecutable("run", true);
        _twin.Change("link", p => File.CreateSymbolicLink(p, "dir"));
        _twin.Change("broken", p => File.CreateSymbolicLink(p, "\u00e9/missing"));
        Assert.True(await _twin.AddAsync(null));

        // What is behind a link is not in the repository.
        Assert.False(await _twin.AddAsync(null, "link/file"));
        _twin.Change("dir", p => Directory.Delete(p, recursive: true));
        _twin.Change("dir", p => File.CreateSymbolicLink(p, "other"));
        _twin.Write("other/file", "two\n");
        Assert.False(await _twin.AddAsync(null, "dir/file"));
        Assert.True(await _twin.AddAsync(null, "dir"));

        _twin.Configure("core.fileMode", "false");
        _twin.SetExecutable("run", false);
        _twin.Write("run", "changed\n");
        Assert.True(await _twin.AddAsync(null));
    }

    [Fact]
    public async Task Special_file_is_refused_if_it_is_given()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var pipe = Path.Join(_twin.Mine.Path, "pipe");
        using (var process = System.Diagnostics.Process.Start("mkfifo", [pipe]))
        {
            await process.WaitForExitAsync(Token);
        }

        await _twin.Repository.AddAllAsync(cancellationToken: Token);
        await Assert.ThrowsAsync<GitException>(() => _twin.Repository.AddAsync(["pipe"], cancellationToken: Token));
        Assert.Empty(_twin.Mine.Git("ls-files"));
    }

    [Fact]
    public async Task Line_endings_are_converted_and_irreversible_changes_reported()
    {
        _twin.Configure("core.autocrlf", "input");
        _twin.Write("a.txt", "a\r\nb\r\n");
        _twin.Write("binary", "\0\r\n");
        Assert.True(await _twin.AddAsync(null));
        Assert.Equal("a\nb", _twin.Mine.Git("show", ":a.txt"));

        _twin.Write("b.txt", "a\r\nb\r\n");
        var result = await _twin.Repository.AddAsync(["b.txt"], cancellationToken: Token);
        Assert.Contains("b.txt", Assert.Single(result.Warnings), StringComparison.Ordinal);

        _twin.Git("rm", "-q", "--cached", "--ignore-unmatch", "b.txt");
        _twin.Configure("core.safecrlf", "true");
        Assert.False(await _twin.AddAsync(null, "b.txt"));
        Assert.False(await _twin.AddAsync(null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("text")]
    [InlineData("text=auto")]
    [InlineData("-text")]
    public async Task Large_file_is_added(string? attributes)
    {
        if (attributes is not null)
        {
            _twin.Write(".gitattributes", $"* {attributes}\n");
        }

        var random = new Random(1);
        var binary = new byte[(5 * 1024 * 1024) + 1];
        random.NextBytes(binary);
        _twin.Change("binary", p => File.WriteAllBytes(p, binary));
        _twin.Change("text", p => File.WriteAllText(p, string.Concat(Enumerable.Repeat("line\r\n", 1_000_000))));
        Assert.True(await _twin.AddAsync(null));
        _twin.Mine.Git("fsck", "--strict");
    }

    [Fact]
    public async Task Change_during_the_same_second_is_seen()
    {
        var time = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _twin.Write("a", "one\n");
        _twin.Change("a", p => File.SetLastWriteTimeUtc(p, time.AddMilliseconds(100)));
        _twin.Git("add", "a");
        _twin.Write("a", "two\n");
        _twin.Change("a", p => File.SetLastWriteTimeUtc(p, time.AddMilliseconds(200)));

        // Git relies on properties that .NET does not give, and does not see it either if they are the same.
        await _twin.Repository.AddAllAsync(cancellationToken: Token);
        Assert.Equal("two", _twin.Mine.Git("show", ":a"));
    }

    [Fact]
    public async Task Conflict_is_resolved()
    {
        foreach (var git in new[] { _twin.Mine, _twin.Theirs })
        {
            var id = git.GitWithInput("x"u8, "hash-object", "-w", "--stdin");
            var lines = $"100644 {id} 1\ta\n100755 {id} 2\ta\n100644 {id} 3\ta\n100644 {id} 1\tgone\n100644 {id} 3\tgone\n";
            git.GitWithInput(Encoding.UTF8.GetBytes(lines), "update-index", "--index-info");
        }

        _twin.Write("a", "resolved\n");
        Assert.True(await _twin.AddAsync(null, "a"));
        Assert.True(await _twin.AddAsync(null, "gone"));
        Assert.DoesNotContain("gone", _twin.Mine.Git("ls-files"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Case_of_the_index_is_kept()
    {
        _twin.Configure("core.ignoreCase", "true");
        _twin.Write("Dir/File", "one\n");
        Assert.True(await _twin.AddAsync(null));
        if (OperatingSystem.IsLinux())
        {
            _twin.Write("dir/other", "two\n");
            Assert.True(await _twin.AddAsync(null, "dir/other"));
        }
        else
        {
            _twin.Write("dir/file", "two\n");
            await _twin.Repository.AddAsync(["DIR/file"], cancellationToken: Token);
            _twin.Write("Dir/other", "three\n");
            await _twin.Repository.AddAsync(["dir/OTHER"], cancellationToken: Token);
        }

        Assert.Equal("Dir/File\nDir/other", _twin.Mine.Git("ls-files"));
    }

    [Fact]
    public async Task Submodule_follows_the_commit_of_its_repository()
    {
        var git = _twin.Mine;
        git.Git("init", "-q", "-b", "main", "module");
        await Assert.ThrowsAsync<GitException>(() => _twin.Repository.AddAsync(["module"], cancellationToken: Token));
        git.Git("-C", "module", "commit", "-q", "--allow-empty", "-m", "one");

        // Git only prints a warning.
        var error = await Assert.ThrowsAsync<GitException>(() => _twin.Repository.AddAllAsync(cancellationToken: Token));
        Assert.Contains(".gitmodules", error.Message, StringComparison.Ordinal);
        Assert.Empty(git.Git("ls-files"));

        await File.WriteAllTextAsync(Path.Join(git.Path, ".gitmodules"), "[submodule \"m\"]\n\tpath = module\n\turl = ./m\n", Token);
        await _twin.Repository.AddAllAsync(cancellationToken: Token);
        Assert.Equal($"160000 {git.Git("-C", "module", "rev-parse", "HEAD")} 0\tmodule", git.Git("ls-files", "-s", "module"));

        git.Git("-C", "module", "commit", "-q", "--allow-empty", "-m", "two");
        await _twin.Repository.AddAsync(["module"], cancellationToken: Token);
        Assert.Equal($"160000 {git.Git("-C", "module", "rev-parse", "HEAD")} 0\tmodule", git.Git("ls-files", "-s", "module"));

        await File.WriteAllTextAsync(Path.Join(git.Path, "module", "file"), "x", Token);
        await Assert.ThrowsAsync<GitException>(() => _twin.Repository.AddAsync(["module/file"], cancellationToken: Token));

        // Its files would also have to be removed.
        Assert.Equal(
            GitFeature.Submodule,
            (await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => _twin.Repository.RemoveAsync(["module"], cancellationToken: Token))).Feature);
        await _twin.Repository.RemoveAsync(["module"], new GitRemoveOptions { KeepsFiles = true, LosesChanges = true }, Token);
        Assert.Equal(".gitmodules", git.Git("ls-files"));
        Assert.True(File.Exists(Path.Join(git.Path, "module", "file")));
    }

    [Theory]
    [InlineData("lfs", GitFeature.Lfs)]
    [InlineData("other", GitFeature.ExternalFilter)]
    public async Task External_filter_is_an_error_or_ignored(string name, GitFeature feature)
    {
        _twin.Configure($"filter.{name}.clean", "tr a b");
        _twin.Write(".gitattributes", $"z filter={name}\n");
        _twin.Write("a", "one\n");
        _twin.Write("z", "aaa\n");
        var git = _twin.Mine;
        var objects = git.Git("count-objects");

        Assert.True(_twin.Repository.IsAddSupported);
        var error = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => _twin.Repository.AddAllAsync(cancellationToken: Token));
        Assert.Equal(feature, error.Feature);
        Assert.Empty(git.Git("ls-files"));
        Assert.Equal(objects, git.Git("count-objects"));

        _twin.Reopen(new GitRepositoryOptions { Lfs = GitUnsupportedFeatureBehavior.Ignore, ExternalFilters = GitUnsupportedFeatureBehavior.Ignore });
        await _twin.Repository.AddAllAsync(cancellationToken: Token);
        Assert.Equal("aaa", git.Git("show", ":z"));

        // Git must still see what the filter would change.
        Assert.Contains("AM z", git.Git("status", "--short"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task File_that_must_not_be_in_the_working_tree_is_refused()
    {
        _twin.Write("a", "one\n");
        _twin.Git("add", "a");
        _twin.Git("update-index", "--skip-worktree", "a");
        foreach (var operation in new Func<Task>[]
        {
            () => _twin.Repository.AddAsync(["a"], cancellationToken: Token), () => _twin.Repository.RemoveAsync(["a"], cancellationToken: Token),
        })
        {
            Assert.Equal(GitFeature.SparseCheckout, (await Assert.ThrowsAsync<GitFeatureNotSupportedException>(operation)).Feature);
        }

        _twin.Check();
    }

    [Fact]
    public async Task Locked_index_and_cancellation_change_nothing()
    {
        _twin.Write("a", "one\n");
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _twin.Repository.AddAllAsync(cancellationToken: canceled.Token));

        var path = Path.Join(_twin.Mine.Path, ".git", "index.lock");
        await File.WriteAllTextAsync(path, "", Token);
        await Assert.ThrowsAsync<GitLockedException>(() => _twin.Repository.AddAllAsync(cancellationToken: Token));
        await Assert.ThrowsAsync<GitLockedException>(() => _twin.Repository.CommitAsync("m", cancellationToken: Token));
        File.Delete(path);
        await _twin.Repository.AddAllAsync(cancellationToken: Token);
        Assert.Equal("a", _twin.Mine.Git("ls-files"));
    }

    public void Dispose() => _twin.Dispose();
}
