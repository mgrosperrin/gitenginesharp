using GitEngineSharp.Tests;

namespace GitEngineSharp.Client.Tests;

public class DiskCloneTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(GitHashAlgorithm.Sha1)]
    [InlineData(GitHashAlgorithm.Sha256)]
    public async Task Clone_is_the_same_as_that_of_Git(GitHashAlgorithm algorithm)
    {
        await using var server = await FetchServer.StartAsync(algorithm: algorithm);
        server.Repository.Git("tag", "elsewhere", server.Repository.Git("commit-tree", "-m", "x", "main^{tree}"));
        await CompareAsync(server, "default", []);
        await CompareAsync(server, "bare", ["--bare"]);
        await CompareAsync(server, "branch", ["--single-branch", "--branch=other"], new GitFetchOptions { Branches = ["other"] });
        await CompareAsync(server, "untagged", ["--no-tags"], new GitFetchOptions { Tags = GitTagFetchMode.None });
        await CompareAsync(server, "depth", ["--depth=2", "--no-single-branch"], new GitFetchOptions { Depth = 2 });
        await CompareAsync(server, "named", ["--origin=server"], new GitFetchOptions { RemoteName = "server" });

        server.Repository.Git("checkout", "-q", "--detach");
        await CompareAsync(server, "guessed", []);
        server.Commit("HEAD", 1);
        await CompareAsync(server, "detached", []);
        server.Repository.Git("symbolic-ref", "HEAD", "refs/heads/missing");
        await CompareAsync(server, "unborn", []);

        await using var empty = await FetchServer.StartAsync(algorithm: algorithm, commits: 0);
        await CompareAsync(empty, "empty", []);
        await CompareAsync(empty, "empty-bare", ["--bare"]);
    }

    [Fact]
    public async Task Clone_can_be_used_at_once()
    {
        await using var server = await FetchServer.StartAsync();
        var local = new LocalRepository(server.Repository, Path.Join(server.Repository.Root, "a", "b"));
        using (var clone = await CloneAsync(server, local.FullPath, new GitCloneOptions { WithoutFiles = true }))
        {
            Assert.Equal(server.Resolve("main"), clone.Head.TargetId);
            Assert.Equal(5, clone.CountHistory(clone.Head.TargetId!.Value, null, Cancellation));
            server.Commit("main", 1);
            Assert.Equal("refs/remotes/origin/main", Assert.Single((await server.Remote.FetchAsync(clone, null, Cancellation)).Updates).Name.ToString());
        }

        local.AssertClean();
        local.Git("checkout", "-q", "main");
        Assert.Equal("", local.Git("status", "--porcelain"));
        Assert.True(File.Exists(Path.Join(local.FullPath, "file")));
    }

    [Fact]
    public async Task Failure_deletes_only_what_was_created()
    {
        await using var server = await FetchServer.StartAsync();
        var root = Path.Join(server.Repository.Root, "root");
        var path = Path.Join(root, "a", "b");
        Directory.CreateDirectory(root);

        // Before anything: files would have to be written.
        var error = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => server.Remote.CloneAsync(path, null, Cancellation));
        Assert.Equal(GitFeature.Checkout, error.Feature);
        Assert.Empty(Directory.GetFileSystemEntries(root));

        foreach (var isBare in new[] { false, true })
        {
            var options = new GitCloneOptions { IsBare = isBare, WithoutFiles = true };
            await Assert.ThrowsAsync<GitInvalidDataException>(
                () => CloneAsync(server, path, options with { Fetch = new GitFetchOptions { MaxPackLength = 1000 } }));
            Assert.Empty(Directory.GetFileSystemEntries(root));

            using var source = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            server.BeforeUpload = () =>
            {
                if (Directory.Exists(path))
                {
                    source.Cancel();
                }
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CloneAsync(server, path, options, source.Token));
            Assert.Empty(Directory.GetFileSystemEntries(root));

            // Someone else writes a file in the meantime.
            if (!isBare)
            {
                server.BeforeUpload = () =>
                {
                    if (Directory.Exists(path))
                    {
                        File.WriteAllText(Path.Join(path, "mine"), "");
                        throw new InvalidOperationException();
                    }
                };
                await Assert.ThrowsAnyAsync<Exception>(() => CloneAsync(server, path, options));
                Assert.Equal([Path.Join(path, "mine")], Directory.GetFileSystemEntries(path));
                await Assert.ThrowsAsync<GitException>(() => CloneAsync(server, path, options));
                Directory.Delete(Path.Join(root, "a"), recursive: true);
            }

            server.BeforeUpload = null;
        }

        // An empty directory is accepted, and stays.
        Directory.CreateDirectory(path);
        await Assert.ThrowsAsync<GitException>(
            () => CloneAsync(server, path, new GitCloneOptions { IsBare = true, Fetch = new GitFetchOptions { Branches = ["missing"] } }));
        Assert.Empty(Directory.GetFileSystemEntries(path));
        (await CloneAsync(server, path, new GitCloneOptions { IsBare = true })).Dispose();
    }

    [Fact]
    public async Task Configuration_of_the_user_applies()
    {
        await using var server = await FetchServer.StartAsync();
        server.Repository.Git("symbolic-ref", "HEAD", "refs/heads/missing");
        var configuration = Path.Join(server.Repository.Root, "empty.config");
        await File.WriteAllTextAsync(
            configuration, "[clone]\n\tdefaultRemoteName = upstream\n\trejectShallow = true\n[branch]\n\tautoSetupRebase = always\n", Cancellation);
        await CompareAsync(server, "configured", []);

        await File.WriteAllTextAsync(Path.Join(server.Repository.Path, ".git", "shallow"), $"{server.Resolve("main~1")}\n", Cancellation);
        var path = Path.Join(server.Repository.Root, "rejected");
        var error = await Assert.ThrowsAsync<GitException>(() => CloneAsync(server, path, new GitCloneOptions { IsBare = true }));
        Assert.Contains("truncated", error.Message, StringComparison.Ordinal);

        foreach (var text in new[] { "[transfer]\n\tfsckObjects = true\n", "[protocol]\n\tallow = never\n" })
        {
            await File.WriteAllTextAsync(configuration, text, Cancellation);
            await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => CloneAsync(server, path, new GitCloneOptions { IsBare = true }));
        }

        Assert.False(Directory.Exists(path));
    }

    private static async Task CompareAsync(FetchServer server, string name, string[] arguments, GitFetchOptions? options = null)
    {
        var git = server.Repository;
        var theirs = new LocalRepository(git, Path.Join(git.Root, name + "-theirs"));
        var ours = new LocalRepository(git, Path.Join(git.Root, name + "-ours"));
        git.Git(["clone", "-q", "--no-checkout", "--template=", .. arguments, $"file://{git.Path}", theirs.FullPath]);
        var isBare = arguments.Contains("--bare");
        (await CloneAsync(server, ours.FullPath, new GitCloneOptions { IsBare = isBare, WithoutFiles = !isBare, Fetch = options })).Dispose();

        Assert.Equal(theirs.GetState($"file://{git.Path}"), ours.GetState(server.Url), ignoreLineEndingDifferences: true);
        Assert.Equal(theirs.Git("for-each-ref", "--format=%(refname) %(*objectname)"), ours.Git("for-each-ref", "--format=%(refname) %(*objectname)"));
        ours.AssertClean();
    }

    private static Task<GitRepository> CloneAsync(FetchServer server, string path, GitCloneOptions options, CancellationToken? cancellationToken = null) =>
        server.Remote.CloneAsync(path, options, LocalRepository.GetEnvironment(server.Repository), cancellationToken ?? Cancellation);
}
