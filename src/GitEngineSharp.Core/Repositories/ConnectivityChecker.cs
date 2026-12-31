using GitEngineSharp.Objects;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// Checks that nothing is missing before references are changed, as Git does: a server could send an incomplete pack.
/// </summary>
/// <param name="store">The objects that are already there, and complete.</param>
/// <param name="pack">The objects that were received, or null.</param>
/// <param name="shallow">The commits whose parents are not needed.</param>
internal sealed class ConnectivityChecker(MemoryObjectStore store, MemoryPack? pack, IReadOnlySet<ObjectId> shallow)
{
    private readonly HashSet<ObjectId> _found = [];

    // Each object is added at most once, whatever the number of its references.
    private readonly Stack<ObjectId> _remaining = [];

    /// <summary>The objects of the pack that are needed, all of them once <see cref="Check"/> has succeeded.</summary>
    public IReadOnlySet<ObjectId> Found => _found;

    /// <summary>Adds an object that is needed.</summary>
    /// <param name="id">The object.</param>
    /// <param name="expected">The type that it must have, or <see cref="GitObjectType.None"/> for any type.</param>
    /// <exception cref="GitInvalidDataException">The object is missing or has another type.</exception>
    public void Add(ObjectId id, GitObjectType expected)
    {
        var known = store.FindType(id);
        var type = known
            ?? (pack is not null && pack.Entries.TryGetValue(id, out var entry)
                ? entry.Type
                : throw new GitInvalidDataException($"The server did not send the object {id}, which is needed."));
        if (expected != GitObjectType.None && type != expected)
        {
            throw new GitInvalidDataException($"The object {id} is of type {type}, not {expected}.");
        }

        if (known is null && _found.Add(id) && type != GitObjectType.Blob)
        {
            _remaining.Push(id);
        }
    }

    /// <summary>Adds the parents of a commit that is already there, but no longer limits the history.</summary>
    public void AddParents(ObjectId id, CancellationToken cancellationToken)
    {
        if (store.Read(id, cancellationToken) is { Type: GitObjectType.Commit } commit)
        {
            AddParents(id, CommitFormat.Read(commit.Content.Span, store.Algorithm));
        }
    }

    /// <summary>Follows all that was added.</summary>
    /// <exception cref="GitInvalidDataException">An object is missing, malformed or does not have the expected type.</exception>
    public void Check(CancellationToken cancellationToken)
    {
        while (_remaining.TryPop(out var id))
        {
            AddDependencies(id, pack!.Reader.Read(pack.Entries[id].Offset, cancellationToken));
        }
    }

    private void AddDependencies(ObjectId id, PackObject value)
    {
        switch (value.Type)
        {
            case GitObjectType.Commit:
                var commit = CommitFormat.Read(value.Content.Span, store.Algorithm);
                Add(commit.TreeId, GitObjectType.Tree);
                AddParents(id, commit);
                break;
            case GitObjectType.Tag:
                var (target, type) = TagFormat.ReadTarget(value.Content.Span, store.Algorithm);
                Add(target, type);
                break;
            case GitObjectType.Tree:
                foreach (var entry in TreeFormat.Read(value.Content, store.Algorithm))
                {
                    // The commit of a submodule belongs to another repository.
                    if (entry.Mode != GitFileMode.Submodule)
                    {
                        Add(entry.Id, entry.Mode == GitFileMode.Directory ? GitObjectType.Tree : GitObjectType.Blob);
                    }
                }

                break;
        }
    }

    private void AddParents(ObjectId id, CommitFields commit)
    {
        if (!shallow.Contains(id))
        {
            foreach (var parent in commit.ParentIds)
            {
                Add(parent, GitObjectType.Commit);
            }
        }
    }
}
