using System.Text;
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
        using (var clone = await CloneAsync(server, local.FullPath, new GitCloneOptions()))
        {
            Assert.True(File.Exists(Path.Join(local.FullPath, "file")));
            Assert.Equal(server.Resolve("main"), clone.Head.TargetId);
            Assert.Equal(5, clone.CountHistory(clone.Head.TargetId!.Value, null, Cancellation));
            server.Commit("main", 1);
            Assert.Equal("refs/remotes/origin/main", Assert.Single((await server.Remote.FetchAsync(clone, new GitFetchOptions { RemoteName = "origin" }, Cancellation)).Updates).Name.ToString());
        }

        local.AssertClean();
        Assert.Equal("", local.Git("status", "--porcelain"));
    }

    [Fact]
    public async Task Failure_during_the_checkout_leaves_nothing()
    {
        await using var server = await FetchServer.StartAsync();
        var git = server.Repository;
        Directory.CreateDirectory(Path.Join(git.Path, "dir", "sub"));
        await File.WriteAllTextAsync(Path.Join(git.Path, "dir", "sub", "x"), "\u20ac", Cancellation);
        git.Git("add", "dir");
        await File.WriteAllTextAsync(Path.Join(git.Path, ".gitattributes"), "x working-tree-encoding=ISO-8859-1\n", Cancellation);
        git.Git("add", ".gitattributes");
        git.Git("commit", "-q", "-m", "m");
        var path = Path.Join(git.Root, "local");

        // The application stops when it receives the warning, once all the files are written.
        var options = new GitCloneOptions { OnWarning = _ => throw new InvalidOperationException() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => CloneAsync(server, path, options));
        Assert.False(Directory.Exists(path));
        var warnings = new List<string>();
        (await CloneAsync(server, path, new GitCloneOptions { OnWarning = warnings.Add })).Dispose();
        Assert.Single(warnings);

        await File.WriteAllTextAsync(Path.Join(git.Path, ".gitattributes"), "x filter=lfs\n", Cancellation);
        git.Git("commit", "-q", "-m", "m", ".gitattributes");
        path = Path.Join(git.Root, "other");
        var error = await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => CloneAsync(server, path, new GitCloneOptions()));
        Assert.Equal(GitFeature.Lfs, error.Feature);
        Assert.False(Directory.Exists(path));
        var ignored = new GitRepositoryOptions { Lfs = GitUnsupportedFeatureBehavior.Ignore };
        (await CloneAsync(server, path, new GitCloneOptions { RepositoryOptions = ignored })).Dispose();
        Assert.Equal("\u20ac", await File.ReadAllTextAsync(Path.Join(path, "dir", "sub", "x"), Cancellation));
    }

    [Fact]
    public async Task Failure_deletes_only_what_was_created()
    {
        await using var server = await FetchServer.StartAsync();
        var root = Path.Join(server.Repository.Root, "root");
        var path = Path.Join(root, "a", "b");
        Directory.CreateDirectory(root);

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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Repository_that_appears_in_the_meantime_is_not_touched(bool isBare, bool exists)
    {
        await using var server = await FetchServer.StartAsync();
        var path = Path.Join(server.Repository.Root, "a", "b");
        if (exists)
        {
            Directory.CreateDirectory(path);
        }

        string[]? files = null;
        server.BeforeUpload = () =>
        {
            if (files is null)
            {
                server.Repository.Git(["init", "-q", .. isBare ? ["--bare"] : Array.Empty<string>(), path]);
                files = GetFiles();
            }
        };
        await Assert.ThrowsAsync<GitException>(() => CloneAsync(server, path, new GitCloneOptions { IsBare = isBare, WithoutFiles = !isBare }));
        Assert.NotEmpty(files!);
        Assert.Equal(files, GetFiles());

        string[] GetFiles() => [.. Directory.GetFileSystemEntries(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task Objects_are_protected_until_the_references_designate_them()
    {
        await using var server = await FetchServer.StartAsync();

        // The lock of the template stops the clone just before its last references.
        var template = Directory.CreateDirectory(Path.Join(server.Repository.Root, "template")).FullName;
        await File.WriteAllTextAsync(Path.Join(template, "HEAD.lock"), "", Cancellation);
        await File.WriteAllTextAsync(
            Path.Join(server.Repository.Root, "empty.config"),
            $"[init]\n\ttemplateDir = {template.Replace('\\', '/')}\n[core]\n\tfilesRefLockTimeout = 60000\n",
            Cancellation);
        var local = new LocalRepository(server.Repository, Path.Join(server.Repository.Root, "local"));
        var clone = Task.Run(() => CloneAsync(server, local.FullPath, new GitCloneOptions { WithoutFiles = true }), Cancellation);
        while (!clone.IsCompleted && !File.Exists(Path.Join(local.FullPath, ".git", "packed-refs")))
        {
            await Task.Delay(5, Cancellation);
        }

        await Task.Delay(50, Cancellation);
        Assert.False(clone.IsCompleted);
        Assert.Single(local.GetPackFiles("*.keep"));
        File.Delete(Path.Join(local.GitDirectory, "HEAD.lock"));
        (await clone).Dispose();
        local.AssertClean();
    }

    [Fact]
    public async Task Branch_whose_name_is_not_UTF_8_is_refused()
    {
        await using var server = await FetchServer.StartAsync();
        var git = Path.Join(server.Repository.Path, ".git");
        await File.WriteAllBytesAsync(
            Path.Join(git, "packed-refs"), [.. Encoding.ASCII.GetBytes($"{server.Resolve("main")} refs/heads/caf"), 0xE9, (byte)'\n'], Cancellation);
        await File.WriteAllBytesAsync(Path.Join(git, "HEAD"), [.. "ref: refs/heads/caf"u8, 0xE9, (byte)'\n'], Cancellation);
        var path = Path.Join(server.Repository.Root, "local");
        await Assert.ThrowsAsync<GitFeatureNotSupportedException>(() => CloneAsync(server, path, new GitCloneOptions { WithoutFiles = true }));
        Assert.False(Directory.Exists(path));

        // The same branch, in a repository on the disk.
        await File.WriteAllTextAsync(Path.Join(git, "HEAD"), "ref: refs/heads/missing\n", Cancellation);
        (await CloneAsync(server, path, new GitCloneOptions { IsBare = true, Fetch = new GitFetchOptions { Tags = GitTagFetchMode.None } })).Dispose();
        await File.WriteAllBytesAsync(Path.Join(path, "HEAD"), [.. "ref: refs/heads/caf"u8, 0xE9, (byte)'\n'], Cancellation);
        using var bare = new LocalRepository(server.Repository, path).Open();
        Assert.ThrowsAny<GitException>(() => GitRemote.Open(bare));
        using var remote = GitRemote.Open(bare, "origin", httpOptions: server.HttpOptions);
        Assert.False(remote.IsFetchSupported);
        Assert.True(remote.IsPushSupported);
        await Assert.ThrowsAnyAsync<GitException>(() => remote.FetchAsync(bare, null, Cancellation));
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

        var rule = $"[url \"https://elsewhere.example.com/\"]\n\tinsteadOf = {server.Url[..12]}\n";
        foreach (var text in new[] { rule, "[transfer]\n\tfsckObjects = true\n", "[protocol]\n\tallow = never\n" })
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
