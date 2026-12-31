using GitEngineSharp.History;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Fetching;

/// <summary>Decides how the references of a repository change after a fetch. Nothing is written before <see cref="Apply"/>.</summary>
/// <param name="repository">The repository.</param>
/// <param name="objects">The objects, including those that were received.</param>
/// <param name="action">What the logs must say about the origin of the changes, such as "fetch origin".</param>
internal sealed class ReferenceChanges(GitRepository repository, IObjectStore objects, string action)
{
    private readonly IReferenceStore _references = repository.References;
    private readonly Dictionary<GitPath, GitReference> _old = repository.GetReferences().ToDictionary(r => r.Name);
    private readonly ReferenceNames _names = new(
        repository.GetReferences().Select(r => r.Name), repository.Configuration?.GetBoolean("core.ignoreCase") == true);

    private readonly List<ReferenceUpdate> _deletions = [];
    private readonly List<ReferenceUpdate> _updates = [];
    private readonly List<GitReferenceUpdate> _results = [];
    private CommitGraph? _graph;

    /// <summary>What was decided, in the order of the names.</summary>
    public IReadOnlyList<GitReferenceUpdate> Results => [.. _results.OrderBy(r => r.Name)];

    public bool Exists(GitPath name) => _old.ContainsKey(name);

    /// <summary>Deletes the references that <paramref name="isStale"/> designates.</summary>
    /// <param name="isStale">Tells whether a reference is no longer on the server.</param>
    /// <param name="checkedOut">The branches that must stay, with the worktrees that use them.</param>
    public void Prune(Func<GitPath, bool> isStale, IReadOnlyDictionary<GitPath, string> checkedOut)
    {
        foreach (var (name, reference) in _old.Where(r => r.Value.SymbolicTarget is null && r.Key.Bytes.StartsWith("refs/"u8) && isStale(r.Key)))
        {
            if (checkedOut.TryGetValue(name, out var directory))
            {
                Reject(name, reference.TargetId, null, $"The branch is checked out in '{directory}'.");
                continue;
            }

            _names.Remove(name);
            _deletions.Add(new ReferenceUpdate(name, null) { Expected = ReferenceValue.To(reference.TargetId!.Value), FollowsSymbolic = false });
            _results.Add(new GitReferenceUpdate(name, reference.TargetId, null, GitReferenceUpdateStatus.Deleted));
        }
    }

    /// <summary>Creates or changes a reference, or rejects the change.</summary>
    public void Store(StoredReference stored, CancellationToken cancellationToken)
    {
        var (name, id) = (stored.Destination, stored.Source.Id!.Value);
        var reference = _old.GetValueOrDefault(name);
        var old = reference?.TargetId;
        if (reference is not null && old == id && reference.SymbolicTarget is null)
        {
            return;
        }

        var isTag = name.Bytes.StartsWith("refs/tags/"u8);
        bool? isFastForward = old is null || isTag ? null : IsFastForward(old.Value, id, cancellationToken);
        var reason = reference?.SymbolicTarget is not null ? "The local reference is symbolic."
            : isTag && old is not null && !stored.IsForced ? "The tag already exists with another value."
            : isFastForward == false && !stored.IsForced ? "The new value would lose commits of the old one: this is not a fast-forward."
            : name.Bytes.StartsWith("refs/heads/"u8) && objects.FindType(id) != GitObjectType.Commit ? "A branch must designate a commit."
            : reference is null ? _names.FindConflict(name) ?? _references.GetObstacle(name)
            : null;
        if (reason is not null)
        {
            Reject(name, old, id, reason);
            return;
        }

        var source = stored.Source.Name;
        var kind = isTag && old is not null ? "updating tag"
            : isFastForward == true ? "fast-forward"
            : isFastForward == false ? "forced-update"
            : source.Bytes.StartsWith("refs/tags/"u8) ? "storing tag"
            : source.Bytes.StartsWith("refs/heads/"u8) ? "storing head"
            : "storing ref";
        _names.Add(name);
        _updates.Add(new ReferenceUpdate(name, ReferenceValue.To(id))
        {
            Expected = ReferenceValue.To(old ?? ObjectId.Null(id.Algorithm)),
            FollowsSymbolic = false,
            Message = $"{action}: {kind}",
        });
        _results.Add(new GitReferenceUpdate(name, old, id, old is null ? GitReferenceUpdateStatus.Created : GitReferenceUpdateStatus.Updated));
    }

    /// <summary>Writes the changes.</summary>
    /// <param name="beforeCommit">What to do once nothing prevents them any more.</param>
    public void Apply(Action beforeCommit)
    {
        // A file cannot take the place of a directory, or the reverse, in a single step.
        var added = new ReferenceNames(_updates.Select(u => u.Name), ignoresCase: false);
        var first = _deletions.Where(d => added.FindConflict(d.Name) is not null).ToList();
        if (first.Count > 0)
        {
            _references.Update(first, null, CancellationToken.None);
        }

        _references.Update([.. _deletions.Except(first), .. _updates], beforeCommit, CancellationToken.None);
    }

    private void Reject(GitPath name, ObjectId? old, ObjectId? id, string reason) =>
        _results.Add(new GitReferenceUpdate(name, old, id, GitReferenceUpdateStatus.Rejected, reason));

    /// <summary>Whether the old commit is in the history of the new one, or null if these are not commits.</summary>
    private bool? IsFastForward(ObjectId old, ObjectId id, CancellationToken cancellationToken)
    {
        var (first, second) = (objects.Peel(old, cancellationToken), objects.Peel(id, cancellationToken));
        if (objects.FindType(first) != GitObjectType.Commit || objects.FindType(second) != GitObjectType.Commit)
        {
            return null;
        }

        try
        {
            _graph ??= new CommitGraph(objects);
            var (oldCommit, newCommit) = (_graph.Get(first, cancellationToken), _graph.Get(second, cancellationToken));
            return MergeBaseFinder.Find(_graph, oldCommit, newCommit, cancellationToken).Contains(first);
        }
        catch (GitException e) when (e is GitTruncatedHistoryException or GitObjectNotFoundException)
        {
            // As far as we know, commits are lost.
            return false;
        }
    }
}
