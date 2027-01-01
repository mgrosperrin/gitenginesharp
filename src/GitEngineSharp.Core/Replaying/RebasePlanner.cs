namespace GitEngineSharp.Replaying;

/// <summary>Lists the commits to rebase, like "git rebase".</summary>
internal sealed class RebasePlanner(GitRepository repository, GitRebaseOptions options)
{
    private readonly PatchIdentifier _patches = new(repository);

    public GitRebasePlan Create(ObjectId branchId, ObjectId upstreamId, ObjectId ontoId, CancellationToken cancellationToken)
    {
        var commits = new List<GitCommit>();
        var selection = new GitHistoryOptions { Excluded = [upstreamId], Order = GitHistoryOrder.Topological };
        foreach (var commit in repository.GetHistory(branchId, selection, cancellationToken))
        {
            if (commits.Count == options.MaxCommits)
            {
                throw new GitException($"There are more than {options.MaxCommits} commits to rebase.");
            }

            commits.Add(commit);
        }

        commits.Reverse();
        var simple = commits.Where(c => c.ParentIds.Count < 2).ToList();
        var applied = FindApplied(simple, branchId, upstreamId, cancellationToken);
        return new GitRebasePlan(ontoId, [.. simple.Where(c => !applied.Contains(c.Id)).Select(c => new GitRebaseStep(c.Id))])
        {
            MergeIds = [.. commits.Where(c => c.ParentIds.Count > 1).Select(c => c.Id)],
            AppliedIds = [.. simple.Select(c => c.Id).Where(applied.Contains)],
        };
    }

    /// <summary>Finds the commits whose changes are also those of a commit that only the other branch has.</summary>
    private HashSet<ObjectId> FindApplied(List<GitCommit> commits, ObjectId branchId, ObjectId upstreamId, CancellationToken cancellationToken)
    {
        var applied = new HashSet<ObjectId>();
        if (commits.Count == 0)
        {
            return applied;
        }

        // The contents are only read if the same files are changed.
        var candidates = commits.ToLookup(c => PatchIdentifier.GetSummary(_patches.GetChanges(c, cancellationToken)));
        var ids = new Dictionary<ObjectId, string>();
        var count = 0;
        foreach (var other in repository.GetHistory(upstreamId, new GitHistoryOptions { Excluded = [branchId] }, cancellationToken))
        {
            if (count++ == options.MaxComparedCommits)
            {
                throw new GitException($"The other branch has more than {options.MaxComparedCommits} commits to compare with those to rebase.");
            }

            if (other.ParentIds.Count > 1)
            {
                continue;
            }

            var changes = _patches.GetChanges(other, cancellationToken);
            var same = candidates[PatchIdentifier.GetSummary(changes)].Where(c => !applied.Contains(c.Id)).ToList();
            if (same.Count > 0)
            {
                var id = _patches.GetId(changes, cancellationToken);
                applied.UnionWith(same.Where(c => GetId(c) == id).Select(c => c.Id));
            }
        }

        return applied;

        string GetId(GitCommit commit)
        {
            if (!ids.TryGetValue(commit.Id, out var id))
            {
                ids.Add(commit.Id, id = _patches.GetId(_patches.GetChanges(commit, cancellationToken), cancellationToken));
            }

            return id;
        }
    }
}
