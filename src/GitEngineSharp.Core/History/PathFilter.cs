using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.History;

/// <summary>Compares some files or directories between two trees, without reading what surrounds them.</summary>
internal sealed class PathFilter
{
    private readonly MemoryObjectStore _store;
    private readonly ReadOnlyMemory<byte>[][] _paths;

    public PathFilter(MemoryObjectStore store, IEnumerable<GitPath> paths)
    {
        _store = store;
        _paths = [.. paths.Select(Split)];
    }

    /// <param name="left">A tree, or null for an empty one.</param>
    /// <param name="right">Another tree.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public bool AreSame(ObjectId? left, ObjectId right, CancellationToken cancellationToken) =>
        left == right || _paths.All(p => AreSame(left, right, p, cancellationToken));

    private bool AreSame(ObjectId? left, ObjectId? right, ReadOnlyMemory<byte>[] path, CancellationToken cancellationToken)
    {
        for (var i = 0; i < path.Length && left != right; i++)
        {
            var (x, y) = (Find(left, path[i].Span, cancellationToken), Find(right, path[i].Span, cancellationToken));
            if (i == path.Length - 1)
            {
                return x?.Id == y?.Id && x?.Mode == y?.Mode;
            }

            (left, right) = (GetTree(x), GetTree(y));
        }

        return true;
    }

    private GitTreeEntry? Find(ObjectId? tree, ReadOnlySpan<byte> name, CancellationToken cancellationToken)
    {
        if (tree is not { } id)
        {
            return null;
        }

        var value = _store.Read(id, cancellationToken) ?? throw new GitObjectNotFoundException(id);
        foreach (var entry in TreeFormat.Read(value.Content, _store.Algorithm))
        {
            if (entry.Name.Bytes.SequenceEqual(name))
            {
                return entry;
            }
        }

        return null;
    }

    private static ObjectId? GetTree(GitTreeEntry? entry) => entry is { Mode: GitFileMode.Directory } ? entry.Value.Id : null;

    private static ReadOnlyMemory<byte>[] Split(GitPath path)
    {
        // A final "/" is allowed, as in Git.
        var rest = path.Bytes is [.. var start, (byte)'/'] ? path.Memory[..start.Length] : path.Memory;
        var parts = new List<ReadOnlyMemory<byte>>();
        while (true)
        {
            var end = rest.Span.IndexOf((byte)'/');
            var part = end < 0 ? rest : rest[..end];
            if (part.IsEmpty || part.Span.SequenceEqual("."u8) || part.Span.SequenceEqual(".."u8))
            {
                throw new ArgumentException($"'{path}' is not a path from the root of the repository.", nameof(path));
            }

            parts.Add(part);
            if (end < 0)
            {
                return [.. parts];
            }

            rest = rest[(end + 1)..];
        }
    }
}
