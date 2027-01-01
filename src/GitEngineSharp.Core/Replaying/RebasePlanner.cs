namespace GitEngineSharp.Replaying;

/// <summary>Lists the commits to rebase, like "git rebase".</summary>
internal sealed class RebasePlanner(GitRepository repository, GitRebaseOptions options)
{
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
        var patches = new PatchIdentifier(repository, repository.ReadCommit(repository.Objects.Peel(branchId, cancellationToken), cancellationToken).TreeId);

        // As in Git, commits that change nothing are never the same.
        var candidates = commits.Select(c => (Commit: c, Changes: patches.GetChanges(c, cancellationToken)))
            .Where(c => c.Changes.Count > 0)
            .ToLookup(c => PatchIdentifier.GetSummary(c.Changes), c => c.Commit);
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

            var changes = patches.GetChanges(other, cancellationToken);
            var same = candidates[PatchIdentifier.GetSummary(changes)].Where(c => !applied.Contains(c.Id)).ToList();
            if (same.Count > 0)
            {
                var id = patches.GetId(changes, cancellationToken);
                applied.UnionWith(same.Where(c => GetId(c) == id).Select(c => c.Id));
            }
        }

        return applied;

        string GetId(GitCommit commit)
        {
            if (!ids.TryGetValue(commit.Id, out var id))
            {
                ids.Add(commit.Id, id = patches.GetId(patches.GetChanges(commit, cancellationToken), cancellationToken));
            }

            return id;
        }
    }
}
