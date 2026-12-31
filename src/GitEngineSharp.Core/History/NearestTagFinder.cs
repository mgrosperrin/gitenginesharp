namespace GitEngineSharp.History;

/// <summary>Finds the nearest tag of a commit, like "git describe".</summary>
internal static class NearestTagFinder
{
    /// <summary>The number of tags that are compared, from the most recent ones. This is the documented default of Git.</summary>
    private const int MaxCandidates = 10;

    /// <returns>The nearest tag, or null if there is none.</returns>
    /// <exception cref="GitTruncatedHistoryException">The missing history could change the result.</exception>
    public static GitNearestTag? Find(
        GitRepository repository, CommitGraph graph, CommitNode commit, GitNearestTagOptions options, CancellationToken cancellationToken)
    {
        var tags = FindTags(repository, options, cancellationToken);
        if (tags.TryGetValue(commit.Id, out var tag))
        {
            return new GitNearestTag(tag.Reference, commit.Id, 0);
        }

        var candidates = Walk(graph, commit, tags, options, cancellationToken, out var truncated);
        if (candidates.Count == 0)
        {
            return truncated.Count > 0 ? throw new GitTruncatedHistoryException() : null;
        }

        var nearest = candidates.MinBy(c => c.Distance)!;

        // The missing history could contain a nearer tag, or show that another candidate is nearer. That of the nearest tag, and only of
        // it and of those that come before it, has no effect.
        var rivals = candidates.Where(c => c != nearest && (c.Reached & nearest.Bit) == 0).Aggregate(0, (bits, c) => bits | c.Bit);
        if (truncated.Any(reached => (reached & nearest.Bit) == 0 || (reached & rivals) != 0))
        {
            throw new GitTruncatedHistoryException();
        }

        // The walk stops before it has seen everything, and wrong dates can mislead it. This also reports what is missing further.
        var range = new GitHistoryOptions
        {
            Excluded = [nearest.CommitId],
            FirstParentOnly = options.FirstParentOnly,
        };
        var distance = new HistoryWalker(graph, [commit.Id], range, cancellationToken).Walk(cancellationToken).Count();
        return new GitNearestTag(tags[nearest.CommitId].Reference, nearest.CommitId, distance);
    }

    /// <summary>Finds the tags in the history, and counts for each of them the commits that do not come before it.</summary>
    /// <param name="graph">The history.</param>
    /// <param name="start">The commit to describe.</param>
    /// <param name="tags">The tag of each commit.</param>
    /// <param name="options">What to look for.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <param name="truncated">For each commit whose parents are missing, the candidates that come from it.</param>
    private static List<Candidate> Walk(
        CommitGraph graph,
        CommitNode start,
        Dictionary<ObjectId, Tag> tags,
        GitNearestTagOptions options,
        CancellationToken cancellationToken,
        out List<int> truncated)
    {
        var candidates = new List<Candidate>();
        truncated = [];

        // The candidates from which each commit can be reached, one bit for each. They come before the commit is taken from the queue.
        var reached = new Dictionary<ObjectId, int> { [start.Id] = 0 };
        var queue = new DateQueue<CommitNode>();
        queue.Add(start, start.Date);
        var count = 0;
        while (queue.TryTake(out var node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bits = reached[node.Id];
            if (tags.ContainsKey(node.Id))
            {
                if (candidates.Count == MaxCandidates)
                {
                    break;
                }

                var candidate = new Candidate(node.Id, 1 << candidates.Count, bits) { Distance = count };
                candidates.Add(candidate);
                bits |= candidate.Bit;
            }

            count++;
            foreach (var candidate in candidates)
            {
                candidate.Distance += (bits & candidate.Bit) == 0 ? 1 : 0;
            }

            if (node.IsTruncated)
            {
                truncated.Add(bits);
            }

            foreach (var parent in options.FirstParentOnly ? node.ParentIds.Take(1) : node.ParentIds)
            {
                if (reached.TryGetValue(parent, out var before))
                {
                    reached[parent] = before | bits;
                }
                else
                {
                    reached.Add(parent, bits);
                    var next = graph.Get(parent, cancellationToken);
                    queue.Add(next, next.Date);
                }
            }
        }

        return candidates;
    }

    private static Dictionary<ObjectId, Tag> FindTags(
        GitRepository repository, GitNearestTagOptions options, CancellationToken cancellationToken)
    {
        var tags = new Dictionary<ObjectId, Tag>();
        var targets = new Dictionary<ObjectId, ObjectId>();
        foreach (var reference in repository.GetReferences("refs/tags/"))
        {
            if (reference.TargetId is not { } id || options.Filter?.Invoke(reference) == false)
            {
                continue;
            }

            var isAnnotated = repository.Objects.FindType(id) == GitObjectType.Tag;
            var commitId = Peel(repository, id, targets, cancellationToken);
            if (repository.Objects.FindType(commitId) != GitObjectType.Commit || (!isAnnotated && !options.IncludesLightweightTags))
            {
                continue;
            }

            var tag = new Tag(reference, isAnnotated ? repository.ReadTag(id, cancellationToken).Tagger?.UnixTimeSeconds ?? 0 : null);
            if (!tags.TryGetValue(commitId, out var other) || tag.Date > (other.Date ?? long.MinValue))
            {
                tags[commitId] = tag;
            }
        }

        return tags;
    }

    /// <summary>Follows annotated tags, each of them once: a hostile repository can have many that designate one another.</summary>
    private static ObjectId Peel(
        GitRepository repository, ObjectId id, Dictionary<ObjectId, ObjectId> targets, CancellationToken cancellationToken)
    {
        var followed = new List<ObjectId>();
        while (repository.Objects.FindType(id) == GitObjectType.Tag)
        {
            cancellationToken.ThrowIfCancellationRequested();
            followed.Add(id);
            id = targets.TryGetValue(id, out var target) ? target : repository.ReadTag(id, cancellationToken).TargetId;
        }

        foreach (var tag in followed)
        {
            targets[tag] = id;
        }

        return id;
    }

    /// <param name="Reference">The reference.</param>
    /// <param name="Date">When the tag was created, or null for a lightweight one.</param>
    private sealed record Tag(GitReference Reference, long? Date);

    /// <param name="commitId">The commit that has the tag.</param>
    /// <param name="bit">The number of the candidate.</param>
    /// <param name="reached">The candidates from which this one can be reached.</param>
    private sealed class Candidate(ObjectId commitId, int bit, int reached)
    {
        public ObjectId CommitId { get; } = commitId;

        public int Bit { get; } = bit;

        public int Reached { get; } = reached;

        public int Distance { get; set; }
    }
}
