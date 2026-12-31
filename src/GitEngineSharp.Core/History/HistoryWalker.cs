namespace GitEngineSharp.History;

/// <summary>Lists commits from the most recent ones, like "git log". For a single walk.</summary>
internal sealed class HistoryWalker
{
    /// <summary>
    /// How many commits to look at beyond the point where, if all the dates were right, nothing more could be excluded.
    /// </summary>
    private const int MarginForWrongDates = 100;

    private readonly CommitGraph _graph;
    private readonly GitHistoryOptions _options;
    private readonly PathFilter? _filter;
    private readonly DateQueue<Item> _queue = new();
    private readonly Dictionary<ObjectId, Item> _items = [];

    // The commits that the caller excluded by name.
    private readonly HashSet<ObjectId> _limits = [];

    // Commits whose parents are all excluded. Without this, the parents of a merge would be visited once for each of its children.
    private readonly HashSet<ObjectId> _withExcludedParents = [];

    // Including commits that were not reached yet: this is known as soon as a commit that comes from them is read.
    private readonly HashSet<ObjectId> _excluded = [];

    // How many commits of the queue are not excluded.
    private int _pending;

    public HistoryWalker(CommitGraph graph, IEnumerable<ObjectId> tips, GitHistoryOptions options, CancellationToken cancellationToken)
    {
        _graph = graph;
        _options = options;
        _filter = options.Paths.Count > 0 ? new PathFilter(graph.Store, options.Paths) : null;
        foreach (var id in tips)
        {
            Enqueue(graph.Resolve(id, cancellationToken));
        }

        foreach (var id in options.Excluded)
        {
            var node = graph.Resolve(id, cancellationToken);
            _limits.Add(node.Id);
            Exclude(node.Id);
            ExcludeParents(node);
            Enqueue(node);
        }
    }

    /// <exception cref="GitTruncatedHistoryException">A commit that matters is not in the repository.</exception>
    public IEnumerable<ObjectId> Walk(CancellationToken cancellationToken)
    {
        IEnumerable<Item> items = _options.Order != GitHistoryOrder.Default ? Sort(Select(cancellationToken))
            : _options.Excluded.Count > 0 ? Select(cancellationToken)
            : Discover(cancellationToken);
        return items.Where(i => !i.IsHidden).Select(i => i.Node.Id);
    }

    /// <summary>Gives commits as soon as they are found, when there is nothing to exclude.</summary>
    private IEnumerable<Item> Discover(CancellationToken cancellationToken)
    {
        while (_queue.TryTake(out var item))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Follow(item, cancellationToken);
            yield return item;
            if (item.Node.IsTruncated && !_options.AllowTruncatedHistory)
            {
                throw new GitTruncatedHistoryException();
            }
        }
    }

    /// <summary>Finds all the commits before giving the first one: it could be excluded later.</summary>
    private List<Item> Select(CancellationToken cancellationToken)
    {
        var selected = new List<Item>();
        var oldest = long.MaxValue;
        var margin = MarginForWrongDates;
        var isUncertain = false;
        while (_queue.Count > 0 && (_pending > 0 || (selected.Count > 0 && (_queue.NextDate >= oldest || margin-- > 0))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _queue.TryTake(out var item);
            if (!IsExcluded(item))
            {
                _pending--;
                Follow(item, cancellationToken);
                selected.Add(item);
                oldest = Math.Min(oldest, item.Node.Date);
                continue;
            }

            foreach (var parent in item.Node.ParentIds)
            {
                var node = _graph.Get(parent, cancellationToken);
                Exclude(parent);
                ExcludeParents(node);
                Enqueue(node);
            }

            // What is still to be listed, or what was just found with the same date, could be in the missing history of what is excluded.
            isUncertain |= item.Node.IsTruncated && (_pending > 0 || item.Node.Date >= oldest);
        }

        selected.RemoveAll(IsExcluded);
        isUncertain |= selected.Exists(i => i.Node.IsTruncated);
        if (isUncertain && selected.Count > 0 && !_options.AllowTruncatedHistory)
        {
            throw new GitTruncatedHistoryException();
        }

        return selected;
    }

    /// <summary>Never gives a commit before all those that come from it.</summary>
    private IEnumerable<Item> Sort(List<Item> selected)
    {
        // The number of children that were not given yet.
        var children = selected.ToDictionary(i => i, _ => 0);
        foreach (var parent in selected.SelectMany(GetParents))
        {
            children[parent]++;
        }

        // Either the most recent one, or the last one that became available: this finishes a branch before starting another one.
        var byDate = new DateQueue<Item>();
        var lastFirst = new Stack<Item>();
        var isByDate = _options.Order == GitHistoryOrder.Date;
        var tips = selected.Where(i => children[i] == 0).ToList();
        foreach (var tip in isByDate ? tips : tips.AsEnumerable().Reverse())
        {
            Add(tip);
        }

        while (isByDate ? byDate.TryTake(out var item) : lastFirst.TryPop(out item!))
        {
            yield return item;
            foreach (var parent in GetParents(item))
            {
                if (--children[parent] == 0)
                {
                    Add(parent);
                }
            }
        }

        IEnumerable<Item> GetParents(Item item) =>
            item.ParentIds.Select(id => _items.GetValueOrDefault(id)).OfType<Item>().Where(children.ContainsKey);

        void Add(Item item)
        {
            if (isByDate)
            {
                byDate.Add(item, item.Node.Date);
            }
            else
            {
                lastFirst.Push(item);
            }
        }
    }

    /// <summary>Chooses the parents that matter, and adds them to the queue.</summary>
    private void Follow(Item item, CancellationToken cancellationToken)
    {
        item.ParentIds = item.Node.ParentIds;
        if (_filter is not null)
        {
            Simplify(item, _filter, cancellationToken);
        }

        foreach (var parent in _options.FirstParentOnly ? item.ParentIds.Take(1) : item.ParentIds)
        {
            Enqueue(_graph.Get(parent, cancellationToken));
        }
    }

    /// <summary>
    /// The default "history simplification" that the documentation of "git log" describes. Excluded parents only matter if there is no
    /// other one, except those that the caller excluded by name: they are the limit of what is listed, not a branch beside it.
    /// </summary>
    private void Simplify(Item item, PathFilter filter, CancellationToken cancellationToken)
    {
        if (item.ParentIds.Length == 0)
        {
            item.IsHidden = filter.AreSame(null, item.Node.TreeId, cancellationToken);
            return;
        }

        var (hasRelevantParent, differsFromRelevant, differsFromOther) = (false, false, false);
        for (var i = 0; i < item.ParentIds.Length; i++)
        {
            var id = item.ParentIds[i];
            var isRelevant = !_excluded.Contains(id) || _limits.Contains(id);
            hasRelevantParent |= isRelevant;
            if (i > 0 && _options.FirstParentOnly)
            {
                break;
            }

            var isSame = filter.AreSame(_graph.Get(id, cancellationToken).TreeId, item.Node.TreeId, cancellationToken);
            if (isSame && isRelevant)
            {
                // This parent alone explains the content.
                item.ParentIds = [id];
                item.IsHidden = true;
                return;
            }

            differsFromRelevant |= !isSame && isRelevant;
            differsFromOther |= !isSame && !isRelevant;
        }

        item.IsHidden = hasRelevantParent ? !differsFromRelevant : !differsFromOther;
    }

    private void Enqueue(CommitNode node)
    {
        var item = new Item(node);
        if (_items.TryAdd(node.Id, item))
        {
            _queue.Add(item, node.Date);
            _pending += IsExcluded(item) ? 0 : 1;
        }
    }

    private bool IsExcluded(Item item) => _excluded.Contains(item.Node.Id);

    /// <summary>Excludes a commit, with all its ancestors that are known.</summary>
    private void Exclude(ObjectId id)
    {
        var remaining = new Stack<ObjectId>([id]);
        while (remaining.TryPop(out var current))
        {
            if (!_excluded.Add(current))
            {
                continue;
            }

            // It is in the queue until its parents are chosen.
            if (_items.TryGetValue(current, out var item) && item.ParentIds is null)
            {
                _pending--;
            }

            foreach (var parent in _graph.FindRead(current)?.ParentIds ?? [])
            {
                remaining.Push(parent);
            }
        }
    }

    private void ExcludeParents(CommitNode node)
    {
        if (_withExcludedParents.Add(node.Id))
        {
            foreach (var parent in node.ParentIds)
            {
                Exclude(parent);
            }
        }
    }

    private sealed class Item(CommitNode node)
    {
        public CommitNode Node { get; } = node;

        /// <summary>The parents to follow, or null as long as the commit is in the queue.</summary>
        public ObjectId[] ParentIds { get; set; } = null!;

        /// <summary>Whether the commit does not change the requested paths.</summary>
        public bool IsHidden { get; set; }
    }
}
