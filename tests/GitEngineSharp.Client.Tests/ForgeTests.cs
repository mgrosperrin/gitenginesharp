using System.Globalization;

namespace GitEngineSharp.Client.Tests;

/// <summary>
/// Pushes to real servers, in repositories that are only used for this. The scheduled workflow gives their URL and a token.
/// </summary>
public class ForgeTests
{
    private static readonly GitIdentity Identity = new("GitEngineSharp tests", "tests@gitenginesharp.invalid", DateTimeOffset.UtcNow);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory(Explicit = true)]
    [InlineData("URL_GITHUB_TEST_SHA1", "TOKEN_GITHUB_TEST", GitHashAlgorithm.Sha1)]
    [InlineData("URL_GITHUB_TEST_SHA256", "TOKEN_GITHUB_TEST", GitHashAlgorithm.Sha256)]
    [InlineData("URL_AZURE_TEST", "TOKEN_AZURE_TEST", GitHashAlgorithm.Sha1)]
    public async Task Versions_are_published_then_retrieved(string url, string token, GitHashAlgorithm algorithm)
    {
        using var remote = new GitRemote(GetSetting(url), GitCredentials.Basic("token", GetSetting(token)));

        // The first run creates the branch. The next ones add to it.
        var before = await remote.GetBranchAsync("gitenginesharp-tests", Cancellation);
        Assert.Equal(algorithm, before.HashAlgorithm);
        var first = await PublishAsync(remote, before, "first");
        var between = await remote.GetBranchAsync("gitenginesharp-tests", Cancellation);
        Assert.Equal(first, between.CommitId);
        await PublishAsync(remote, between, "second");

        // The state that was read first is out of date.
        var (commit, tree) = CreateVersion(before, "late");
        Assert.Equal(GitPushStatus.ReferenceMoved, (await remote.PushAsync(commit, tree, before, Cancellation)).Status);

        // What was published can be retrieved, first without its history.
        var options = new GitFetchOptions { Branches = ["gitenginesharp-tests"], Depth = 1 };
        using var clone = await remote.CloneAsync(options, Cancellation);
        var last = clone.ReadCommit(clone.Head.TargetId!.Value, Cancellation);
        Assert.True(clone.IsShallow);
        Assert.Contains("second", last.Message, StringComparison.Ordinal);

        // A fetch only receives the new commit, its two trees and its two changed files.
        var third = await PublishAsync(remote, await remote.GetBranchAsync("gitenginesharp-tests", Cancellation), "third");
        var result = await remote.FetchAsync(clone, new GitFetchOptions { Branches = options.Branches }, Cancellation);
        Assert.Equal((third, 5), (Assert.Single(result.Updates).NewId!.Value, result.ReceivedObjectCount));

        await remote.FetchAsync(clone, new GitFetchOptions { Branches = options.Branches, Depth = GitFetchOptions.UnlimitedDepth }, Cancellation);
        Assert.False(clone.IsShallow);
        Assert.True(clone.Contains(first));
    }

    [Theory(Explicit = true)]
    [InlineData("URL_GITHUB_TEST_SHA1")]
    [InlineData("URL_GITHUB_TEST_SHA256")]
    [InlineData("URL_AZURE_TEST")]
    public async Task Wrong_token_is_refused_without_being_shown(string url)
    {
        const string Token = "this-token-does-not-exist";
        using var remote = new GitRemote(GetSetting(url), GitCredentials.Basic("token", Token));

        var error = await Assert.ThrowsAsync<GitHttpException>(() => remote.GetBranchAsync("main", Cancellation));

        Assert.DoesNotContain(Token, error.ToString(), StringComparison.Ordinal);
    }

    private static async Task<ObjectId> PublishAsync(GitRemote remote, GitBranchTip branch, string version)
    {
        var (commit, tree) = CreateVersion(branch, version);
        var result = await remote.PushAsync(commit, tree, branch, Cancellation);
        Assert.True(result.Status == GitPushStatus.Updated, $"{result.Status}: {result.Reason}");
        return commit.Id;
    }

    private static (GitCommit Commit, GitTreeSnapshot Tree) CreateVersion(GitBranchTip branch, string version)
    {
        var files = new GitTreeBuilder(branch.HashAlgorithm);
        files.AddFile("README.md", "Written by the tests of GitEngineSharp.\n"u8.ToArray());
        files.AddFile("versions/\u00e9t\u00e9.txt", System.Text.Encoding.UTF8.GetBytes($"{version} {DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)}\n"));

        // Large enough to be sent in several pieces, small enough for years of weekly runs.
        var content = new byte[200_000];
        Random.Shared.NextBytes(content);
        files.AddFile("random.bin", content);
        var tree = files.Build();
        ObjectId[] parents = branch.CommitId is { } last ? [last] : [];
        return (GitCommit.Create(tree.Id, parents, Identity, Identity, $"Publish the {version} version"), tree);
    }

    private static string GetSetting(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException($"{name} is not set.");
}
