namespace GitEngineSharp.Packs;

/// <summary>
/// Keeps the contents that were used last, since most deltas share their bases. Without it, the time to read all the objects of a
/// pack would be multiplied by the length of the chains. Several threads can use it.
/// </summary>
internal sealed class PackCache(long capacity)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(IPackStorage Storage, long Offset), LinkedListNode<Item>> _items = [];

    // The last used one comes first.
    private readonly LinkedList<Item> _order = [];
    private long _length;

    public PackObject? Find(IPackStorage storage, long offset)
    {
        lock (_lock)
        {
            if (!_items.TryGetValue((storage, offset), out var node))
            {
                return null;
            }

            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Content;
        }
    }

    public void Add(IPackStorage storage, long offset, PackObject content)
    {
        // A single large content must not replace all the others.
        if (content.Content.Length > capacity / 2)
        {
            return;
        }

        lock (_lock)
        {
            if (_items.ContainsKey((storage, offset)))
            {
                return;
            }

            _items.Add((storage, offset), _order.AddFirst(new Item(storage, offset, content)));
            _length += content.Content.Length;
            while (_length > capacity)
            {
                var last = _order.Last!.Value;
                _order.RemoveLast();
                _items.Remove((last.Storage, last.Offset));
                _length -= last.Content.Content.Length;
            }
        }
    }

    /// <summary>Forgets a pack.</summary>
    public void Remove(IPackStorage storage)
    {
        lock (_lock)
        {
            for (var node = _order.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.Storage == storage)
                {
                    _order.Remove(node);
                    _items.Remove((storage, node.Value.Offset));
                    _length -= node.Value.Content.Content.Length;
                }

                node = next;
            }
        }
    }

    private sealed record Item(IPackStorage Storage, long Offset, PackObject Content);
}
