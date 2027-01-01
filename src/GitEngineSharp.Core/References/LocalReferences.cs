using GitEngineSharp.Features;
using GitEngineSharp.Repositories;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp.References;

/// <summary>Creates and deletes the branches and the tags of a repository, on the disk or in memory.</summary>
internal static class LocalReferences
{
    private const string BranchPrefix = "refs/heads/";

    /// <summary>Records what prevents changing references.</summary>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void Check(DiskRepository? disk, OperationSupport support)
    {
        if (disk is not null)
        {
            HookFinder.Check(disk, "reference-transaction", support);
        }
    }

    /// <summary>Gives the name of a branch for the user, or the name of another reference as it is.</summary>
    public static string GetShortName(GitPath name) =>
        name.ToString() is var text && text.StartsWith(BranchPrefix, StringComparison.Ordinal) ? text[BranchPrefix.Length..] : text;

    /// <summary>Gives the change that creates a branch.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="name">The full name.</param>
    /// <param name="commitId">The commit.</param>
    /// <param name="origin">What designates the commit, for the log.</param>
    public static ReferenceUpdate CreateBranchUpdate(GitRepository repository, GitPath name, ObjectId commitId, string origin) =>
        new(name, ReferenceValue.To(commitId))
        {
            Expected = ReferenceValue.To(ObjectId.Null(repository.HashAlgorithm)),
            FollowsSymbolic = false,
            Message = $"branch: Created from {origin}",
        };

    public static void CreateBranch(GitRepository repository, GitPath name, ObjectId? startPoint, CancellationToken cancellationToken)
    {
        ThrowIfExists(repository, name);
        var head = repository.Head;
        var start = startPoint ?? head.TargetId ?? throw new GitException("The current branch has no commit yet: a branch cannot be created from it.");
        var commitId = repository.FindCommit(start, cancellationToken)?.Id ?? throw new GitException($"The object {start} is not a commit.");
        var tracking = startPoint is null && repository.Configuration is { } configuration ? BranchTracking.Find(configuration, name, head) : null;
        var origin = startPoint is null ? GetShortName(head.SymbolicTarget ?? "HEAD") : start.ToString();
        repository.References.Update([CreateBranchUpdate(repository, name, commitId, origin)], null, cancellationToken);
        Configure(name, "created", () => tracking?.Write(repository.Configuration!));
    }

    /// <summary>Changes the settings of a branch that has just been changed itself. A failure must say that it was.</summary>
    /// <exception cref="GitException">The settings cannot be changed.</exception>
    public static void Configure(GitPath branch, string change, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            throw new GitException($"The branch '{Show(branch)}' was {change}, but its settings in the configuration could not be changed. {e.Message}", e);
        }
    }

    public static void CreateTag(GitRepository repository, GitPath name, ObjectId targetId, CancellationToken cancellationToken)
    {
        ThrowIfExists(repository, name);
        if (!repository.Contains(targetId))
        {
            throw new GitObjectNotFoundException(targetId);
        }

        var update = new ReferenceUpdate(name, ReferenceValue.To(targetId))
        {
            Expected = ReferenceValue.To(ObjectId.Null(repository.HashAlgorithm)),
            FollowsSymbolic = false,
        };
        repository.References.Update([update], null, cancellationToken);
    }

    public static void DeleteTag(GitRepository repository, GitPath name, CancellationToken cancellationToken) =>
        Delete(repository, name, Find(repository, name), cancellationToken);

    public static void DeleteBranch(GitRepository repository, GitPath name, bool isForced, CancellationToken cancellationToken)
    {
        var branch = Find(repository, name);
        if (repository.Head.SymbolicTarget == name
            || (repository.Disk is { } disk && CheckedOutBranches.Find(disk, (DiskReferenceStore)repository.References).ContainsKey(name)))
        {
            throw new GitException($"The branch '{Show(name)}' cannot be deleted: a worktree uses it.");
        }

        if (!isForced && !IsMerged(repository, branch, cancellationToken))
        {
            throw new GitException($"The branch '{Show(name)}' has commits that are not merged. They would be lost.");
        }

        Delete(repository, name, branch, cancellationToken);
        if (repository.Configuration is { } configuration)
        {
            var section = BranchTracking.GetSection(name) + ".";
            var keys = configuration.Entries
                .Where(e => e.Level == GitConfigurationLevel.Local && e.Key.StartsWith(section, StringComparison.Ordinal) && !e.Key[section.Length..].Contains('.', StringComparison.Ordinal))
                .Select(e => e.Key)
                .Distinct()
                .ToList();
            Configure(name, "deleted", () => keys.ForEach(k => configuration.Remove(k)));
        }
    }

    /// <summary>Whether the upstream branch or, if there is none, the current commit contains a branch.</summary>
    private static bool IsMerged(GitRepository repository, GitReference branch, CancellationToken cancellationToken)
    {
        if (branch.TargetId is not { } tipId)
        {
            return true;
        }

        var upstream = repository.Configuration is { } configuration ? UpstreamFinder.FindName(configuration, branch.Name.ToString()) : null;
        var reference = (upstream is { } name ? repository.FindReference(name)?.TargetId : null) ?? repository.Head.TargetId;
        try
        {
            return reference is { } id && repository.FindMergeBases(tipId, id, cancellationToken).Contains(tipId);
        }
        catch (GitTruncatedHistoryException)
        {
            // Nothing shows that it is merged.
            return false;
        }
    }

    private static void Delete(GitRepository repository, GitPath name, GitReference reference, CancellationToken cancellationToken)
    {
        var expected = reference.SymbolicTarget is { } target ? ReferenceValue.To(target) : ReferenceValue.To(reference.TargetId!.Value);
        repository.References.Update([new ReferenceUpdate(name, null) { Expected = expected, FollowsSymbolic = false }], null, cancellationToken);
    }

    private static GitReference Find(GitRepository repository, GitPath name) =>
        repository.FindReference(name) ?? throw new GitException($"'{Show(name)}' does not exist.");

    private static void ThrowIfExists(GitRepository repository, GitPath name)
    {
        if (repository.References.Read(name) is not null)
        {
            throw new GitException($"'{Show(name)}' already exists.");
        }
    }

    private static string Show(GitPath name) => UntrustedText.Neutralize(name.ToString());
}
