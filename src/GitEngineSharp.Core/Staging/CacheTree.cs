using System.Buffers;
using System.Buffers.Text;

namespace GitEngineSharp.Staging;

/// <summary>
/// A directory of the index and the tree that it would give, if it is known: the "TREE" extension. This avoids creating again the trees
/// of the directories that have not changed.
/// </summary>
internal sealed class CacheTree
{
    public const int UnknownCount = -1;

    private readonly List<(GitPath Name, CacheTree Tree)> _children = [];

    /// <summary>The number of entries of the index in the directory and its subdirectories, or -1 if the tree is not known.</summary>
    public int EntryCount { get; private set; } = UnknownCount;

    /// <summary>The ID of the tree, if it is known.</summary>
    public ObjectId Id { get; private set; }

    /// <summary>Reads the extension.</summary>
    /// <returns>The root, or null if the data are invalid. Like Git, the trees are then created again.</returns>
    public static CacheTree? Read(ReadOnlyMemory<byte> data, GitHashAlgorithm algorithm)
    {
        var root = new CacheTree();
        var parents = new Stack<(CacheTree Tree, int Remaining)>();
        for (var isRoot = true; isRoot || parents.Count > 0; isRoot = false)
        {
            var nameLength = data.Span.IndexOf((byte)0);
            if (nameLength < 0 || isRoot != (nameLength == 0))
            {
                return null;
            }

            var name = data[..nameLength];
            data = data[(nameLength + 1)..];
            var tree = root;
            if (!isRoot)
            {
                tree = new CacheTree();
                var (parent, remaining) = parents.Pop();
                var isSorted = parent._children is not [.., var last] || Compare(last.Name, name.Span) < 0;
                if (!isSorted || name.Span.Contains((byte)'/'))
                {
                    return null;
                }

                parent._children.Add((new GitPath(name), tree));
                if (remaining > 1)
                {
                    parents.Push((parent, remaining - 1));
                }
            }

            if (!TryReadNumber(ref data, (byte)' ', out var entryCount) || !TryReadNumber(ref data, (byte)'\n', out var childCount) || childCount < 0)
            {
                return null;
            }

            if (entryCount >= 0)
            {
                var idLength = ObjectId.GetByteLength(algorithm);
                if (data.Length < idLength)
                {
                    return null;
                }

                tree.Set(new ObjectId(data.Span[..idLength]), entryCount);
                data = data[idLength..];
            }

            if (childCount > 0)
            {
                parents.Push((tree, childCount));
            }
        }

        return data.IsEmpty ? root : null;
    }

    /// <summary>Writes the extension.</summary>
    public void Write(ArrayBufferWriter<byte> output)
    {
        var trees = new Stack<(GitPath Name, CacheTree Tree)>([(default, this)]);
        while (trees.TryPop(out var item))
        {
            var (name, tree) = item;
            output.Write(name.Bytes);
            output.Write("\0"u8);
            WriteNumber(output, tree.EntryCount, (byte)' ');
            WriteNumber(output, tree._children.Count, (byte)'\n');
            if (tree.EntryCount >= 0)
            {
                tree.Id.CopyTo(output.GetSpan(tree.Id.ByteLength));
                output.Advance(tree.Id.ByteLength);
            }

            for (var i = tree._children.Count - 1; i >= 0; i--)
            {
                trees.Push(tree._children[i]);
            }
        }
    }

    /// <summary>Whether the numbers of entries are those of the index. Otherwise, using the trees would give a wrong commit.</summary>
    public bool Matches(List<IndexEntry> entries)
    {
        var trees = new Stack<(CacheTree Tree, int Start, int End, int Offset)>([(this, 0, entries.Count, 0)]);
        while (trees.TryPop(out var item))
        {
            var (tree, start, end, offset) = item;
            if (tree.EntryCount >= 0 && tree.EntryCount != end - start)
            {
                return false;
            }

            foreach (var (name, child) in tree._children)
            {
                var (childStart, childEnd) = IndexSearch.FindDirectory(entries, start, end, offset, name.Bytes);
                trees.Push((child, childStart, childEnd, offset + name.Bytes.Length + 1));
            }
        }

        return true;
    }

    /// <summary>Records the tree of this directory.</summary>
    public void Set(ObjectId id, int entryCount) => (Id, EntryCount) = (id, entryCount);

    /// <summary>Forgets the tree of this directory.</summary>
    public void Forget() => EntryCount = UnknownCount;

    /// <summary>Forgets the trees that contain a path, and those of the directory that had this path.</summary>
    public void Invalidate(GitPath path)
    {
        var tree = this;
        var rest = path.Bytes;
        while (true)
        {
            tree.Forget();
            var slash = rest.IndexOf((byte)'/');
            var position = tree.Find(slash < 0 ? rest : rest[..slash]);
            if (slash < 0 || position < 0)
            {
                if (position >= 0)
                {
                    tree._children.RemoveAt(position);
                }

                return;
            }

            tree = tree._children[position].Tree;
            rest = rest[(slash + 1)..];
        }
    }

    /// <summary>Gives a subdirectory, or null if nothing is known about it.</summary>
    public CacheTree? FindChild(GitPath name) => Find(name.Bytes) is >= 0 and var position ? _children[position].Tree : null;

    /// <summary>Gives a subdirectory, which is created if needed.</summary>
    public CacheTree GetChild(GitPath name)
    {
        var position = Find(name.Bytes);
        if (position < 0)
        {
            position = ~position;
            _children.Insert(position, (name, new CacheTree()));
        }

        return _children[position].Tree;
    }

    /// <summary>Removes the subdirectories that are no longer in the index.</summary>
    public void KeepChildren(HashSet<GitPath> names) => _children.RemoveAll(c => !names.Contains(c.Name));

    /// <summary>The order of the subdirectories in the extension: by size, then by bytes.</summary>
    private static int Compare(GitPath left, ReadOnlySpan<byte> right) =>
        left.Bytes.Length != right.Length ? left.Bytes.Length.CompareTo(right.Length) : left.Bytes.SequenceCompareTo(right);

    private static bool TryReadNumber(ref ReadOnlyMemory<byte> data, byte end, out int number)
    {
        if (!Utf8Parser.TryParse(data.Span, out number, out var length) || length >= data.Length || data.Span[length] != end)
        {
            return false;
        }

        data = data[(length + 1)..];
        return true;
    }

    private static void WriteNumber(ArrayBufferWriter<byte> output, int number, byte end)
    {
        const int MaxLength = 12;
        var span = output.GetSpan(MaxLength);
        Utf8Formatter.TryFormat(number, span, out var length);
        span[length] = end;
        output.Advance(length + 1);
    }

    private int Find(ReadOnlySpan<byte> name)
    {
        var (start, end) = (0, _children.Count);
        while (start < end)
        {
            var middle = start + ((end - start) / 2);
            var order = Compare(_children[middle].Name, name);
            if (order == 0)
            {
                return middle;
            }

            (start, end) = order < 0 ? (middle + 1, end) : (start, middle);
        }

        return ~start;
    }
}
