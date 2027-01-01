namespace GitEngineSharp.Core.Tests.Committing;

public sealed class RemoveTests : IDisposable
{
    private readonly TwinRepositories _twin = new();

    public RemoveTests()
    {
        foreach (var name in new[] { "clean", "local", "staged", "both", "gone", "dir/a", "dir/deep/b" })
        {
            _twin.Write(name, "one\n");
        }

        _twin.Git("add", "-A");
        _twin.Git("commit", "-q", "-m", "one");
        _twin.Write("staged", "staged\n");
        _twin.Write("both", "staged\n");
        _twin.Write("added", "staged\n");
        _twin.Git("add", "staged", "both", "added");
        _twin.Write("both", "changed\n");
        _twin.Write("local", "changed\n");
        _twin.Write("untracked", "untracked\n");
        _twin.Write("dir/untracked", "untracked\n");
        _twin.Change("gone", File.Delete);
    }

    [Theory]
    [InlineData(true, true, "clean")]
    [InlineData(true, false, "local")]
    [InlineData(true, false, "staged")]
    [InlineData(true, false, "added")]
    [InlineData(false, false, "both")]
    [InlineData(true, true, "gone")]
    [InlineData(true, true, "dir")]
    [InlineData(true, true, "dir/deep/", "dir/a")]
    [InlineData(false, false, "untracked")]
    [InlineData(false, false, "clean/")]
    [InlineData(false, false, "clean", "missing")]
    [InlineData(false, false, "clean", "both")]
    public async Task Changes_that_would_be_lost_are_refused_like_Git(bool isAcceptedInIndex, bool isAccepted, params string[] paths)
    {
        Assert.Equal(isAccepted, await _twin.RemoveAsync(null, paths));
        if (!isAccepted)
        {
            Assert.Equal(isAcceptedInIndex, await _twin.RemoveAsync(new GitRemoveOptions { KeepsFiles = true }, paths));
        }
    }

    [Fact]
    public async Task Changes_are_lost_if_asked()
    {
        Assert.True(await _twin.RemoveAsync(new GitRemoveOptions { LosesChanges = true }, "both", "local", "staged", "added", "dir"));
        Assert.False(File.Exists(Path.Join(_twin.Mine.Path, "both")));
        Assert.False(Directory.Exists(Path.Join(_twin.Mine.Path, "dir", "deep")));
        Assert.True(File.Exists(Path.Join(_twin.Mine.Path, "dir", "untracked")));
    }

    [Fact]
    public async Task File_behind_a_link_is_not_deleted()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _twin.Write("../outside/a", "precious\n");
        _twin.Change("dir", p => Directory.Delete(p, recursive: true));
        _twin.Change("dir", p => File.CreateSymbolicLink(p, "../outside"));
        Assert.False(await _twin.RemoveAsync(null, "dir/a"));
        Assert.True(await _twin.RemoveAsync(null, "dir/deep/b"));
        Assert.True(await _twin.RemoveAsync(new GitRemoveOptions { LosesChanges = true }, "dir/a"));

        // Git deletes the file that is outside.
        Assert.True(File.Exists(Path.Join(_twin.Mine.Root, "outside", "a")));
    }

    [Fact]
    public async Task Directory_in_place_of_a_file_is_not_deleted()
    {
        _twin.Change("clean", File.Delete);
        _twin.Write("clean/precious", "x\n");
        Assert.False(await _twin.RemoveAsync(new GitRemoveOptions { LosesChanges = true }, "clean"));
        Assert.True(await _twin.RemoveAsync(new GitRemoveOptions { KeepsFiles = true }, "clean"));
        Assert.True(File.Exists(Path.Join(_twin.Mine.Path, "clean", "precious")));
    }

    [Fact]
    public async Task Index_follows_the_files_if_a_deletion_fails()
    {
        // Another user would not be stopped by the rights of the directory.
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return;
        }

        var directory = Path.Join(_twin.Mine.Path, "dir", "deep");
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(
                () => _twin.Repository.RemoveAsync(["dir"], cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("dir/deep/b", _twin.Mine.Git("ls-files", "dir"));
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public void Dispose() => _twin.Dispose();
}
