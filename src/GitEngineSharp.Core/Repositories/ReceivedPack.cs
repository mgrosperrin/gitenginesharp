using System.Runtime.InteropServices;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>A pack that was just received. Its objects can be read, but do not belong to the repository yet.</summary>
internal sealed class ReceivedPack : IReceivedPack
{
    private readonly IPackStorage _storage;
    private readonly PackCache _cache;
    private readonly Dictionary<ObjectId, PackEntry> _entries;

    public ReceivedPack(
        IPackStorage storage, GitHashAlgorithm algorithm, IReadOnlyList<PackEntry> entries, PackLimits limits, PackCache cache)
    {
        (_storage, _cache) = (storage, cache);
        _entries = new Dictionary<ObjectId, PackEntry>(entries.Count);
        foreach (var entry in entries)
        {
            ref var chosen = ref CollectionsMarshal.GetValueRefOrAddDefault(_entries, entry.Id, out var exists);
            chosen = exists && chosen.Rank <= entry.Rank ? chosen : entry;
        }

        Reader = new PackReader(storage, algorithm, id => _entries.TryGetValue(id, out var entry) ? entry.Offset : null, limits, cache);
    }

    /// <summary>The objects, whose dependencies are not checked.</summary>
    public IReadOnlyDictionary<ObjectId, PackEntry> Entries => _entries;

    public PackReader Reader { get; }

    ReceivedPack IReceivedPack.Content => this;

    /// <summary>Forgets everything about the pack, including in the cache, which would keep it in memory.</summary>
    public void Dispose()
    {
        Reader.Dispose();
        _cache.Remove(_storage);
    }
}
