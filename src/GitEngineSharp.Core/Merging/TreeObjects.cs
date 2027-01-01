using GitEngineSharp.Objects;

namespace GitEngineSharp.Merging;

/// <summary>Finds the objects that a tree needs.</summary>
internal static class TreeObjects
{
    /// <summary>Gives the objects that a tree uses, itself included, among those that were created. The other ones are not read.</summary>
    public static IReadOnlyCollection<ObjectSource> FindUsed(GitTree root, IEnumerable<ObjectSource> created, CancellationToken cancellationToken)
    {
        var sources = new Dictionary<ObjectId, ObjectSource>();
        foreach (var source in created)
        {
            sources.TryAdd(source.Id, source);
        }

        var used = new Dictionary<ObjectId, ObjectSource>();
        var pending = new Stack<ObjectId>([root.Id]);
        while (pending.TryPop(out var id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sources.TryGetValue(id, out var source) || !used.TryAdd(id, source) || source.Type != GitObjectType.Tree)
            {
                continue;
            }

            foreach (var entry in GitTree.Parse(source.Memory!.Value, id.Algorithm).Entries)
            {
                pending.Push(entry.Id);
            }
        }

        return used.Values;
    }
}
