using System.Collections.Concurrent;
using System.IO.Pipelines;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The objects of an in-memory repository. All that an object needs is there too, except the parents of the commits of
/// <see cref="Shallow"/>. Reading is possible from several threads, even while a pack is added.
/// </summary>
internal sealed class MemoryObjectStore(GitHashAlgorithm algorithm) : IRepositoryObjects
{
    /// <summary>As in Git by default.</summary>
    private const long CacheLength = 96 * 1024 * 1024;

    private readonly PackCache _cache = new(CacheLength);
    private readonly ConcurrentDictionary<ObjectId, Location> _locations = [];
    private readonly ConcurrentBag<ReceivedPack> _packs = [];
    private volatile IReadOnlySet<ObjectId> _shallow = new HashSet<ObjectId>();

    public GitHashAlgorithm Algorithm { get; } = algorithm;

    /// <summary>The commits whose parents are treated as if they did not exist. Replaced as a whole, never changed.</summary>
    public IReadOnlySet<ObjectId> Shallow => _shallow;

    public bool IsComplete => true;

    /// <summary>The type of an object, or null if it is not there.</summary>
    public GitObjectType? FindType(ObjectId id) => _locations.TryGetValue(id, out var location) ? location.Type : null;

    public long? FindLength(ObjectId id) => _locations.TryGetValue(id, out var location) ? location.Reader.ReadLength(location.Offset) : null;

    /// <summary>Reads an object, or returns null if it is not there.</summary>
    public PackObject? Read(ObjectId id, CancellationToken cancellationToken) =>
        _locations.TryGetValue(id, out var location) ? location.Reader.Read(location.Offset, cancellationToken) : null;

    /// <summary>Receives a pack, without making its objects available yet.</summary>
    public ValueTask<ReceivedPack> ReceiveAsync(PipeReader input, PackLimits limits, CancellationToken cancellationToken) =>
        ReceiveAsync(input, limits, (id, token) => ValueTask.FromResult(Read(id, token)), cancellationToken);

    public async ValueTask<IReceivedPack> ReceiveAsync(
        PipeReader input, long maxLength, ExternalObjectReader findBase, CancellationToken cancellationToken) =>
        await ReceiveAsync(input, PackLimits.Default with { MaxPackLength = maxLength }, findBase, cancellationToken).ConfigureAwait(false);

    public ValueTask<IObjectAddition> AddAsync(NewObjects objects, CancellationToken cancellationToken)
    {
        foreach (var (pack, needed) in objects.Packs)
        {
            Add(pack.Content, needed, _shallow);
        }

        return ValueTask.FromResult<IObjectAddition>(new Addition(this, objects.NewShallow));
    }

    /// <summary>Makes objects of a pack available, and changes the limits of the history.</summary>
    /// <param name="pack">The pack, or null if only the limits change.</param>
    /// <param name="ids">The objects whose dependencies were checked. The others stay unknown.</param>
    /// <param name="shallow">The new value of <see cref="Shallow"/>.</param>
    public void Add(ReceivedPack? pack, IEnumerable<ObjectId> ids, IReadOnlySet<ObjectId> shallow)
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

    public void Dispose()
    {
        while (_packs.TryTake(out var pack))
        {
            pack.Dispose();
        }
    }

    private async ValueTask<ReceivedPack> ReceiveAsync(
        PipeReader input, PackLimits limits, ExternalObjectReader findBase, CancellationToken cancellationToken)
    {
        var storage = new MemoryPackStorage();
        var (entries, _) = await PackIndexer.ReadAsync(input, storage, Algorithm, findBase, limits, cancellationToken).ConfigureAwait(false);
        return new ReceivedPack(storage, Algorithm, entries, limits, _cache);
    }

    private sealed class Addition(MemoryObjectStore store, IReadOnlySet<ObjectId> shallow) : IObjectAddition
    {
        public void ApplyShallow() => store._shallow = shallow;

        public void Dispose()
        {
        }
    }

    private sealed record Location(PackReader Reader, long Offset, GitObjectType Type);
}
