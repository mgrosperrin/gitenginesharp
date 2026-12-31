using System.Collections.Concurrent;
using System.IO.Pipelines;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The objects of an in-memory repository. All that an object needs is there too, except the parents of the commits of
/// <see cref="Shallow"/>. Reading is possible from several threads, even while a pack is added.
/// </summary>
internal sealed class MemoryObjectStore(GitHashAlgorithm algorithm) : IDisposable
{
    /// <summary>As in Git by default.</summary>
    private const long CacheLength = 96 * 1024 * 1024;

    private readonly PackCache _cache = new(CacheLength);
    private readonly ConcurrentDictionary<ObjectId, Location> _locations = [];
    private readonly ConcurrentBag<MemoryPack> _packs = [];
    private volatile IReadOnlySet<ObjectId> _shallow = new HashSet<ObjectId>();

    public GitHashAlgorithm Algorithm { get; } = algorithm;

    /// <summary>The commits whose parents are treated as if they did not exist. Replaced as a whole, never changed.</summary>
    public IReadOnlySet<ObjectId> Shallow => _shallow;

    /// <summary>The type of an object, or null if it is not there.</summary>
    public GitObjectType? FindType(ObjectId id) => _locations.TryGetValue(id, out var location) ? location.Type : null;

    /// <summary>Reads an object, or returns null if it is not there.</summary>
    public PackObject? Read(ObjectId id, CancellationToken cancellationToken) =>
        _locations.TryGetValue(id, out var location) ? location.Reader.Read(location.Offset, cancellationToken) : null;

    /// <summary>Follows annotated tags up to what they designate. A cycle is impossible: an ID depends on what it designates.</summary>
    public ObjectId Peel(ObjectId id, CancellationToken cancellationToken)
    {
        while (FindType(id) == GitObjectType.Tag)
        {
            id = TagFormat.ReadTarget(Read(id, cancellationToken)!.Value.Content.Span, Algorithm).Id;
        }

        return id;
    }

    /// <summary>Receives a pack, without making its objects available yet.</summary>
    public async ValueTask<MemoryPack> ReceiveAsync(PipeReader input, PackLimits limits, CancellationToken cancellationToken)
    {
        var storage = new MemoryPackStorage();
        var (entries, _) = await PackIndexer.ReadAsync(
            input, storage, Algorithm, (id, token) => ValueTask.FromResult(Read(id, token)), limits, cancellationToken).ConfigureAwait(false);
        return new MemoryPack(storage, Algorithm, entries, limits, _cache);
    }

    /// <summary>Makes objects of a pack available, and changes the limits of the history.</summary>
    /// <param name="pack">The pack, or null if only the limits change.</param>
    /// <param name="ids">The objects whose dependencies were checked. The others stay unknown.</param>
    /// <param name="shallow">The new value of <see cref="Shallow"/>.</param>
    public void Add(MemoryPack? pack, IEnumerable<ObjectId> ids, IReadOnlySet<ObjectId> shallow)
    {
        if (pack is not null)
        {
            _packs.Add(pack);
            foreach (var id in ids)
            {
                var entry = pack.Entries[id];
                _locations.TryAdd(id, new Location(pack.Reader, entry.Offset, entry.Type));
            }
        }

        _shallow = shallow;
    }

    /// <summary>Cancels an addition, when the rest of the operation fails.</summary>
    public void Remove(IEnumerable<ObjectId> ids, IReadOnlySet<ObjectId> shallow)
    {
        foreach (var id in ids)
        {
            _locations.TryRemove(id, out _);
        }

        _shallow = shallow;
    }

    public void Dispose()
    {
        while (_packs.TryTake(out var pack))
        {
            pack.Dispose();
        }
    }

    private sealed record Location(PackReader Reader, long Offset, GitObjectType Type);
}
