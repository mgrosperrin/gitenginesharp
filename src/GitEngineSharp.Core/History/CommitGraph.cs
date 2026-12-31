using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.History;

/// <summary>Reads what a walk needs from commits, each of them once. For a single operation.</summary>
internal sealed class CommitGraph(MemoryObjectStore store)
{
    private readonly Dictionary<ObjectId, CommitNode> _nodes = [];

    // The limits could change during the operation.
    private readonly IReadOnlySet<ObjectId> _shallow = store.Shallow;

    public MemoryObjectStore Store { get; } = store;

    /// <summary>Finds the commit that an ID designates, possibly through annotated tags.</summary>
    /// <exception cref="GitException">There is no such commit.</exception>
    public CommitNode Resolve(ObjectId id, CancellationToken cancellationToken) => Get(Store.Peel(id, cancellationToken), cancellationToken);

    /// <summary>Finds a commit only if it has already been read.</summary>
    public CommitNode? FindRead(ObjectId id) => _nodes.GetValueOrDefault(id);

    /// <exception cref="GitObjectNotFoundException">The commit is missing.</exception>
    /// <exception cref="GitException">The object is not a commit, or is malformed.</exception>
    public CommitNode Get(ObjectId id, CancellationToken cancellationToken)
    {
        if (_nodes.TryGetValue(id, out var node))
        {
            return node;
        }

        var value = Store.Read(id, cancellationToken) ?? throw new GitObjectNotFoundException(id);
        if (value.Type != GitObjectType.Commit)
        {
            throw new GitException($"The object {id} is of type {value.Type}, not {GitObjectType.Commit}.");
        }

        var (tree, parents, date) = CommitFormat.ReadLinks(value.Content.Span, Store.Algorithm);
        var isTruncated = parents.Length > 0 && _shallow.Contains(id);
        node = new CommitNode(id, tree, isTruncated ? [] : parents, date, isTruncated);
        _nodes.Add(id, node);
        return node;
    }
}
