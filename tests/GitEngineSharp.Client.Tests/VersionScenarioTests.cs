using GitEngineSharp.Tests;

namespace GitEngineSharp.Client.Tests;

/// <summary>Reads all that a tool such as GitVersion needs to calculate a version, and compares it with what Git gives.</summary>
public sealed class VersionScenarioTests
{
    private static readonly GitNearestTagOptions VersionTags = new()
    {
        IncludesLightweightTags = true,
        Filter = t => t.Name.ToString().StartsWith("refs/tags/v", StringComparison.Ordinal),
    };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("main")]
    [InlineData("feature/search")]
    [InlineData("release/1.1")]
    [InlineData(null)]
    public async Task Data_of_a_version_are_those_of_git(string? branch)
    {
        await using var server = await StartAsync();
        var local = new LocalRepository(server.Repository, Path.Join(server.Repository.Root, "local"));
        using (await CloneAsync(server, local.FullPath, new GitCloneOptions()))
        {
            // Another instance reads the result, like a tool that runs later.
        }

        // A build server often has no current branch.
        local.Git(branch is null ? ["switch", "-q", "--detach", "origin/feature/search"] : ["switch", "-q", branch]);
        using var repository = GitRepository.Open(local.FullPath);
        var head = repository.Head.TargetId!.Value;
        var main = repository.FindReference("refs/remotes/origin/main")!.TargetId!.Value;

        Assert.Equal(branch is null ? null : $"refs/heads/{branch}", repository.Head.SymbolicTarget?.ToString());
        Assert.Equal(local.Git("rev-parse", "HEAD"), $"{head}");
        Assert.True(repository.GetStatus(cancellationToken: Cancellation).IsClean);
        Assert.False(repository.IsShallow);

        // The last version, and the commits since then.
        var nearest = repository.FindNearestTag(head, VersionTags, Cancellation)!;
        var tag = nearest.Tag.Name.ToString()["refs/tags/".Length..];
        Assert.Equal(local.Git("describe", "--tags", "--match=v*", "--abbrev=0"), tag);
        Assert.Equal(local.Git("rev-list", "--count", $"{tag}..HEAD"), $"{nearest.Distance}");
        var commits = repository.GetHistory(head, new GitHistoryOptions { Excluded = [nearest.CommitId] }, Cancellation).ToList();
        Assert.Equal(Sort(local.Git("log", "--format=%H %s", $"{tag}..HEAD")), Sort(string.Join('\n', commits.Select(c => $"{c.Id} {c.Message.TrimEnd()}"))));

        // All the versions, with the commits that they designate.
        var versions = repository.GetReferences("refs/tags/v")
            .Select(r => $"{r.Name} {repository.GetHistory(r.TargetId!.Value, cancellationToken: Cancellation).First().Id}");
        Assert.Equal(local.Git("for-each-ref", "--format=%(refname) %(if)%(*objectname)%(then)%(*objectname)%(else)%(objectname)%(end)", "refs/tags/v*"), string.Join('\n', versions));

        // Where the branch starts.
        Assert.Equal(local.Git("merge-base", "HEAD", "origin/main"), $"{Assert.Single(repository.FindMergeBases(head, main, Cancellation))}");
        Assert.Equal(
            local.Git("rev-list", "--count", "origin/main..HEAD"),
            $"{repository.CountHistory(head, new GitHistoryOptions { Excluded = [main] }, Cancellation)}");
    }

    [Fact]
    public async Task Shallow_clone_never_gives_a_wrong_version()
    {
        await using var server = await StartAsync();
        var expected = server.Repository.Git("rev-list", "--count", "v1.1.0..main");
        for (var depth = 1; depth < 9; depth++)
        {
            var path = Path.Join(server.Repository.Root, $"depth{depth}");
            using var repository = await CloneAsync(server, path, new GitCloneOptions { Fetch = new GitFetchOptions { Depth = depth } });
            try
            {
                var nearest = repository.FindNearestTag(repository.Head.TargetId!.Value, VersionTags, Cancellation);
                Assert.NotEqual(1, depth);
                Assert.Equal($"refs/tags/v1.1.0 {expected}", $"{nearest?.Tag.Name} {nearest?.Distance}");
            }
            catch (GitTruncatedHistoryException)
            {
                Assert.True(repository.IsShallow);
                Assert.True(depth < 7);
            }
        }
    }

    /// <summary>Creates a server with a main branch, a release branch, a branch in progress and a merged one, and tags of several kinds.</summary>
    private static async Task<FetchServer> StartAsync()
    {
        var server = await FetchServer.StartAsync();
        var git = server.Repository;
        git.Git("tag", "-d", "v1");
        git.Git("tag", "-a", "-m", "First version", "v1.0.0");
        server.Commit("main", 2);
        git.Git("switch", "-q", "-c", "release/1.1");
        server.Commit("release/1.1", 1);
        git.Git("tag", "v1.1.0-rc.1");
        git.Git("switch", "-q", "main");
        git.Git("merge", "-q", "--no-ff", "-m", "Merge the release", "release/1.1");
        git.Git("tag", "-a", "-m", "Second version", "v1.1.0");
        git.Git("tag", "nightly");
        server.Commit("main", 1);
        git.Git("switch", "-q", "-c", "feature/search");
        server.Commit("feature/search", 3);
        git.Git("switch", "-q", "release/1.1");
        server.Commit("release/1.1", 2);
        git.Git("switch", "-q", "main");
        server.Commit("main", 2);
        git.Git("tag", "deployed");
        return server;
    }

    private static Task<GitRepository> CloneAsync(FetchServer server, string path, GitCloneOptions options) =>
        server.Remote.CloneAsync(path, options, LocalRepository.GetEnvironment(server.Repository), Cancellation);

    /// <summary>The order of commits with the same date is not significant.</summary>
    private static string Sort(string lines) => string.Join('\n', lines.Split('\n').Order(StringComparer.Ordinal));
}
