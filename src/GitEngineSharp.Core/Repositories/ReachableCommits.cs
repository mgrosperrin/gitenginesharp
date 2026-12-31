using GitEngineSharp.History;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The commits that the references of a repository designate, directly or not. All that they need is there, unless the repository is damaged.
/// The history is only read as far as necessary.
/// </summary>
/// <param name="store">The objects of the repository.</param>
/// <param name="tips">What the references designate.</param>
internal sealed class ReachableCommits(IObjectStore store, IEnumerable<ObjectId> tips)
{
    private readonly CommitGraph _graph = new(store);
    private readonly DateQueue<CommitNode> _queue = new();
    private readonly HashSet<ObjectId> _found = [];
    private IEnumerable<ObjectId>? _tips = tips;

    /// <summary>
    /// Whether references designate a commit. This can be false by mistake if the date of a commit is wrong: the caller must then check by
    /// itself what the commit needs.
    /// </summary>
    public bool Contains(ObjectId id, CancellationToken cancellationToken)
    {
        if (_tips is not null)
        {
            foreach (var tip in _tips)
            {
                Add(store.Peel(tip, cancellationToken), cancellationToken);
            }

            _tips = null;
        }

        if (_found.Contains(id))
        {
            return true;
        }

        var date = _graph.Get(id, cancellationToken).Date;
        while (_queue.Count > 0 && _queue.NextDate >= date && _queue.TryTake(out var node))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var parent in node.ParentIds)
            {
                Add(parent, cancellationToken);
            }
        }

        return _found.Contains(id);
    }

    private void Add(ObjectId id, CancellationToken cancellationToken)
    {
        if (!_found.Contains(id) && store.FindType(id) == GitObjectType.Commit)
        {
            _found.Add(id);
            var node = _graph.Get(id, cancellationToken);
            _queue.Add(node, node.Date);
        }
    }
}
