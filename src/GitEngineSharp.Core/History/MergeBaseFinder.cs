namespace GitEngineSharp.History;

/// <summary>Finds the best common ancestors of two commits: those that no other common ancestor comes from.</summary>
internal static class MergeBaseFinder
{
    /// <summary>With more results than this, a truncated history is always reported: checking its effect would take too long.</summary>
    private const int MaxCheckedBases = 8;

    /// <summary>From which commits another one can be reached.</summary>
    [Flags]
    private enum Origins
    {
        First = 1,
        Second = 2,
        Both = First | Second,

        /// <summary>A common ancestor comes from the commit, which thus cannot be among the best ones.</summary>
        CommonAncestor = 4,
    }

    /// <returns>The commits, the most recent first.</returns>
    /// <exception cref="GitTruncatedHistoryException">The missing history could change the result.</exception>
    public static ObjectId[] Find(CommitGraph graph, CommitNode first, CommitNode second, CancellationToken cancellationToken)
    {
        if (first.Id == second.Id)
        {
            return [first.Id];
        }

        var origins = new Dictionary<ObjectId, Origins>();
        var common = new List<CommitNode>();
        var queue = new DateQueue<CommitNode>();

        // How many commits of the queue can still lead to another common ancestor. One of them can be there several times.
        var pending = 0;
        var queued = new HashSet<ObjectId>();
        var truncated = new HashSet<ObjectId>();
        Add(first, Origins.First);
        Add(second, Origins.Second);

        // With several results, what comes from each of them must be known in full to discard the others: dates can be wrong.
        while ((pending > 0 || common.Count > 1) && queue.TryTake(out var node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!queued.Remove(node.Id))
            {
                continue;
            }

            var origin = origins[node.Id];
            if (!origin.HasFlag(Origins.CommonAncestor))
            {
                pending--;
            }

            if (origin == Origins.Both)
            {
                // Everything common comes before one of the two commits. If it is itself common, nothing is better.
                if (node.Id == first.Id || node.Id == second.Id)
                {
                    return [node.Id];
                }

                common.Add(node);
                origin |= Origins.CommonAncestor;
            }

            if (node.IsTruncated)
            {
                truncated.Add(node.Id);
            }

            foreach (var parent in node.ParentIds)
            {
                Add(graph.Get(parent, cancellationToken), origin);
            }
        }

        var best = common.Where(n => !origins[n.Id].HasFlag(Origins.CommonAncestor)).OrderByDescending(n => n.Date).ToList();

        // The missing history could contain other common ancestors, or show that one of them comes from another. What is missing before
        // all the results has no effect.
        return truncated.Count == 0 || (best.Count is > 0 and <= MaxCheckedBases && best.TrueForAll(ComesAfterTruncation))
            ? [.. best.Select(n => n.Id)]
            : throw new GitTruncatedHistoryException();

        bool ComesAfterTruncation(CommitNode node) => ReachesAll(graph, node, truncated, cancellationToken);

        void Add(CommitNode node, Origins added)
        {
            var before = origins.GetValueOrDefault(node.Id);
            var after = before | added;
            if (after == before)
            {
                return;
            }

            origins[node.Id] = after;
            var wasPending = queued.Contains(node.Id) && !before.HasFlag(Origins.CommonAncestor);
            var isPending = !after.HasFlag(Origins.CommonAncestor);
            pending += (isPending ? 1 : 0) - (wasPending ? 1 : 0);
            if (queued.Add(node.Id))
            {
                queue.Add(node, node.Date);
            }
        }
    }

    /// <summary>Whether all the given commits are a commit or its ancestors.</summary>
    private static bool ReachesAll(CommitGraph graph, CommitNode start, HashSet<ObjectId> ids, CancellationToken cancellationToken)
    {
        var missing = ids.Count;
        var seen = new HashSet<ObjectId> { start.Id };
        var remaining = new Stack<CommitNode>([start]);
        while (remaining.TryPop(out var node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ids.Contains(node.Id) && --missing == 0)
            {
                return true;
            }

            foreach (var parent in node.ParentIds.Where(seen.Add))
            {
                remaining.Push(graph.Get(parent, cancellationToken));
            }
        }

        return false;
    }
}
