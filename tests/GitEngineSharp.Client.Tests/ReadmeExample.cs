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
        // <edit>
        var branch = await remote.GetBranchAsync("main", cancellationToken);
        await remote.FetchAsync(repository, new GitFetchOptions { Branches = ["main"], Depth = 1 }, cancellationToken);

        var edit = GitTreeBuilder.FromCommit(repository, branch.CommitId!.Value, cancellationToken: cancellationToken);
        edit.SetFile("version.txt", "2.0.0\n"u8.ToArray());
        edit.Remove("src/build.sh");
        var newTree = edit.Build();
        if (!newTree.IsUnchanged)
        {
            var ada = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now);
            var change = GitCommit.Create(newTree.Id, [branch.CommitId.Value], ada, ada, "Version 2.0.0");
            var published = await remote.PushAsync(change, newTree, branch, cancellationToken);
            Console.WriteLine(published.Status);
        }

        // </edit>
        // <compare>
        await remote.FetchAsync(repository, new GitFetchOptions { Branches = ["main"], Depth = 1 }, cancellationToken);
        var newest = repository.FindReference("refs/remotes/origin/main")!.TargetId;
        foreach (var file in repository.GetChanges(latest.Id, newest, cancellationToken: cancellationToken))
        {
            Console.WriteLine($"{file.Kind} {file.Path}");
        }

        // </compare>
    }

    public static async Task CloneToDiskAsync(GitRemote remote, string path, string token, CancellationToken cancellationToken)
    {
        // <disk>
        using var local = await remote.CloneAsync(path, cancellationToken: cancellationToken);
        using var origin = GitRemote.Open(local, "origin", GitCredentials.Basic("ada", token));
        // </disk>
    }

    public static async Task SynchronizeAsync(GitRepository local, GitRemote origin, CancellationToken cancellationToken)
    {
        // <synchronize>
        if (origin.IsFetchSupported)
        {
            var fetched = await origin.FetchAsync(local, cancellationToken: cancellationToken);
            Console.WriteLine($"{fetched.Updates.Count} references");
        }

        var pushed = await origin.PushAsync(local, "main", new GitPushOptions { RemoteBranchName = "copy-of-main" }, cancellationToken);
        Console.WriteLine($"{pushed.Status} {pushed.Reason}");

        // </synchronize>
    }

    public static async Task SwitchAsync(string path, CancellationToken cancellationToken)
    {
        // <switch>
        using var repository = GitRepository.Open(path);
        await repository.SwitchAsync("topic", new GitSwitchOptions { CreatesBranch = true }, cancellationToken);
        await repository.RestoreAsync(["README.md"], cancellationToken: cancellationToken);
        await repository.SwitchAsync("main", cancellationToken: cancellationToken);

        // </switch>
    }

    public static void ReadStatus(string path, CancellationToken cancellationToken)
    {
        // <status>
        using var repository = GitRepository.Open(path);
        var status = repository.GetStatus(cancellationToken: cancellationToken);
        foreach (var entry in status.Entries)
        {
            Console.WriteLine($"{entry.IndexStatus} {entry.WorkingTreeStatus} {entry.Path}");
        }

        // </status>
    }

    public static void ReadVersion(string path, CancellationToken cancellationToken)
    {
        // <version>
        using var project = GitRepository.Open(path);
        var head = project.Head;
        var options = new GitNearestTagOptions
        {
            IncludesLightweightTags = true,
            Filter = t => t.Name.ToString().StartsWith("refs/tags/v", StringComparison.Ordinal),
        };
        var nearest = project.FindNearestTag(head.TargetId!.Value, options, cancellationToken);
        Console.WriteLine(nearest is null ? "No version yet" : $"{nearest.Tag.Name}, {nearest.Distance} commits ago");
        Console.WriteLine(head.SymbolicTarget?.ToString() ?? "No current branch");

        // </version>
    }

    public static async Task CommitAsync(GitRepository repository, GitRemote origin, CancellationToken cancellationToken)
    {
        // <commit>
        if (repository.IsAddSupported && repository.IsCommitSupported && !repository.GetStatus(cancellationToken: cancellationToken).IsClean)
        {
            await repository.AddAllAsync(cancellationToken: cancellationToken);
            var commit = await repository.CommitAsync("Describe the change", cancellationToken: cancellationToken);
            var sent = await origin.PushAsync(repository, "main", cancellationToken: cancellationToken);
            Console.WriteLine($"{commit.Id} {sent.Status}");
        }

        // </commit>
    }

    public static async Task MergeAsync(GitRemote remote, CancellationToken cancellationToken)
    {
        // <merge>
        var target = await remote.GetBranchAsync("main", cancellationToken);
        using var history = await remote.CloneAsync(new GitFetchOptions { Branches = ["main", "topic"] }, cancellationToken);
        var topic = history.FindReference("refs/remotes/origin/topic")!.TargetId!.Value;

        var labels = new GitTreeMergeOptions { OursLabel = "main", TheirsLabel = "topic" };
        var merge = history.MergeTrees(target.CommitId!.Value, topic, labels, cancellationToken);
        if (merge.IsClean)
        {
            var merger = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now);
            var mergeCommit = GitCommit.Create(merge.TreeId, [target.CommitId.Value, topic], merger, merger, "Merge branch 'topic'");
            var sent = await remote.PushAsync(mergeCommit, merge.Tree, target, cancellationToken);
            Console.WriteLine(sent.Status);
        }

        foreach (var conflict in merge.Conflicts)
        {
            Console.WriteLine($"{conflict.Kind}: {conflict.Message}");
        }

        // </merge>
    }

    public static async Task CherryPickAsync(GitRemote remote, CancellationToken cancellationToken)
    {
        // <cherry-pick>
        var release = await remote.GetBranchAsync("release", cancellationToken);
        using var history = await remote.CloneAsync(new GitFetchOptions { Branches = ["main", "release"] }, cancellationToken);
        var fix = history.FindReference("refs/remotes/origin/main")!.TargetId!.Value;

        var options = new GitReplayOptions { Committer = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now), RecordsOrigin = true };
        var picked = history.CherryPick(fix, release.CommitId!.Value, options, cancellationToken);
        if (picked.Commit is { } copy)
        {
            var sent = await remote.PushAsync(copy, picked.Merge.Tree, release, cancellationToken);
            Console.WriteLine(sent.Status);
        }

        // </cherry-pick>
    }

    public static async Task RebaseAsync(GitRemote remote, CancellationToken cancellationToken)
    {
        // <rebase>
        var topic = await remote.GetBranchAsync("topic", cancellationToken);
        using var history = await remote.CloneAsync(new GitFetchOptions { Branches = ["main", "topic"] }, cancellationToken);
        var main = history.FindReference("refs/remotes/origin/main")!.TargetId!.Value;

        var plan = history.PlanRebase(topic.CommitId!.Value, main, cancellationToken: cancellationToken);
        var options = new GitRebaseOptions { Committer = new GitIdentity("Ada", "ada@example.com", DateTimeOffset.Now) };
        var rebase = history.Rebase(plan, options, cancellationToken);
        if (rebase.IsComplete)
        {
            var sent = await remote.ForcePushAsync(rebase, topic, cancellationToken);
            Console.WriteLine(sent.Status);
        }

        // </rebase>
    }
}
