using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Fetching;

/// <summary>
/// Chooses the commits to mention to the server so that it finds what both sides have: from the most recent ones, without those
/// that are already known to be common.
/// </summary>
internal sealed class HaveSelector(MemoryObjectStore store)
{
    private readonly PriorityQueue<ObjectId, long> _queue = new();
    private readonly Dictionary<ObjectId, State> _states = [];

    // The commits of the queue that are not known to be common. The rest of the queue is useless once there are none left.
    private int _pending;

    /// <summary>Adds the tip of a branch or a tag.</summary>
    public void AddTip(ObjectId id, CancellationToken cancellationToken)
    {
        // An annotated tag leads to a commit, sometimes through other tags.
        while (store.FindType(id) == GitObjectType.Tag)
        {
            id = TagFormat.ReadTarget(store.Read(id, cancellationToken)!.Value.Content.Span, store.Algorithm).Id;
        }

        Enqueue(id, isCommon: false, cancellationToken);
    }

    /// <summary>Declares that the server has a commit, and thus its history.</summary>
    public void MarkCommon(ObjectId id, CancellationToken cancellationToken)
    {
        Enqueue(id, isCommon: true, cancellationToken);
        var remaining = new Stack<ObjectId>([id]);
        while (remaining.TryPop(out var current))
        {
            if (!_states.TryGetValue(current, out var state) || state.IsCommon)
            {
                continue;
            }

            state.IsCommon = true;
            if (state.IsQueued)
            {
                _pending--;
                continue;
            }

            foreach (var parent in state.Parents)
            {
                remaining.Push(parent);
            }
        }
    }

    /// <summary>Takes the next commits to mention. None means that there is nothing more to say.</summary>
    public List<ObjectId> Take(int count, CancellationToken cancellationToken)
    {
        var result = new List<ObjectId>();
        while (result.Count < count && _pending > 0 && _queue.TryDequeue(out var id, out _))
        {
            var state = _states[id];
            state.IsQueued = false;
            if (!state.IsCommon)
            {
                _pending--;
                result.Add(id);
            }

            foreach (var parent in state.Parents)
            {
                Enqueue(parent, state.IsCommon, cancellationToken);
                if (state.IsCommon)
                {
                    MarkCommon(parent, cancellationToken);
                }
            }
        }

        return result;
    }

    private void Enqueue(ObjectId id, bool isCommon, CancellationToken cancellationToken)
    {
        if (_states.ContainsKey(id) || store.FindType(id) != GitObjectType.Commit)
        {
            return;
        }

        var commit = CommitFormat.Read(store.Read(id, cancellationToken)!.Value.Content.Span, store.Algorithm);
        _states.Add(id, new State { Parents = store.Shallow.Contains(id) ? [] : commit.ParentIds, IsCommon = isCommon, IsQueued = true });
        _queue.Enqueue(id, -commit.Committer.UnixTimeSeconds);
        _pending += isCommon ? 0 : 1;
    }

    private sealed class State
    {
        public required ObjectId[] Parents { get; init; }

        public bool IsCommon { get; set; }

        public bool IsQueued { get; set; }
    }
}
