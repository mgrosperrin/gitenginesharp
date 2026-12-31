namespace GitEngineSharp.Client.Tests;

/// <summary>The example of the README, which must stay identical: a test compares them and runs it.</summary>
internal static class ReadmeExample
{
    public static GitRemote Connect(string token)
    {
        // <connect>
        using var remote = new GitRemote("https://github.com/ada/application.git", GitCredentials.Basic("ada", token));
        // </connect>
        return remote;
    }

    public static async Task RunAsync(GitRemote remote, CancellationToken cancellationToken)
    {
        // <push>
        var main = await remote.GetBranchAsync("main", cancellationToken);

        var files = new GitTreeBuilder(main.HashAlgorithm);
        files.AddFile("README.md", "# Hello\n"u8.ToArray());
        files.AddFile("src/build.sh", "echo hello\n"u8.ToArray(), GitFileMode.Executable);
        var tree = files.Build();

        var author = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now);
        ObjectId[] parents = main.CommitId is { } last ? [last] : [];
        var commit = GitCommit.Create(tree.Id, parents, author, author, "Say hello");

        var result = await remote.PushAsync(commit, tree, main, cancellationToken);
        if (result.Status is not (GitPushStatus.Updated or GitPushStatus.AlreadyUpToDate))
        {
            Console.WriteLine($"{result.Status}: {result.Reason}");
        }

        // </push>
    }

    public static async Task CloneAsync(GitRemote remote, CancellationToken cancellationToken)
    {
        // <clone>
        using var repository = await remote.CloneAsync(new GitFetchOptions { Branches = ["main"], Depth = 1 }, cancellationToken);
        var latest = repository.ReadCommit(repository.Head.TargetId!.Value, cancellationToken);
        foreach (var entry in repository.ReadTree(latest.TreeId, cancellationToken).Entries)
        {
            Console.WriteLine($"{entry.Mode} {entry.Name}");
        }

        // </clone>
    }
}
