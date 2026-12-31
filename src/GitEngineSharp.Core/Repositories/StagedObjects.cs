using System.IO.Pipelines;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The objects of a repository, with those that were received and checked but do not belong to it yet: a failure leaves nothing behind.
/// For a single operation.
/// </summary>
/// <param name="store">The objects of the repository.</param>
/// <param name="tips">What the references of the repository designate.</param>
internal sealed class StagedObjects(IRepositoryObjects store, IEnumerable<ObjectId> tips) : IObjectStore
{
    private readonly List<(IReceivedPack Pack, IReadOnlySet<ObjectId> Needed)> _packs = [];
    private readonly IReadOnlySet<ObjectId> _oldShallow = store.Shallow;
    private readonly ReachableCommits _reachable = new(store, tips);

    public GitHashAlgorithm Algorithm => store.Algorithm;

    public IReadOnlySet<ObjectId> Shallow { get; private set; } = store.Shallow;

    public GitObjectType? FindType(ObjectId id) =>
        store.FindType(id) ?? (FindPack(id) is { } pack ? pack.Entries[id].Type : null);

    public long? FindLength(ObjectId id) =>
        store.FindLength(id) ?? (FindPack(id) is { } pack ? pack.Reader.ReadLength(pack.Entries[id].Offset) : null);

    public PackObject? Read(ObjectId id, CancellationToken cancellationToken) =>
        store.Read(id, cancellationToken) ?? FindPack(id)?.Reader.Read(FindPack(id)!.Entries[id].Offset, cancellationToken);

    /// <summary>Receives a pack, to give to <see cref="Accept"/> or to dispose of.</summary>
    /// <exception cref="GitInvalidDataException">The pack is malformed or incomplete, or exceeds a limit.</exception>
    public ValueTask<IReceivedPack> ReceiveAsync(PipeReader input, long maxLength, CancellationToken cancellationToken) =>
        store.ReceiveAsync(input, maxLength, (id, token) => ValueTask.FromResult(Read(id, token)), cancellationToken);

    /// <summary>Whether an object is there, with all that it needs.</summary>
    public bool IsComplete(ObjectId id, CancellationToken cancellationToken)
    {
        if (FindType(id) is not { } type)
        {
            return false;
        }

        if (IsTrusted(id, type, cancellationToken))
        {
            return true;
        }

        try
        {
            var checker = CreateChecker(null, Shallow, cancellationToken);
            checker.Add(id, GitObjectType.None);
            checker.Check(cancellationToken);
            return true;
        }
        catch (GitInvalidDataException)
        {
            return false;
        }
    }

    /// <summary>Whether it is already known that nothing that an object needs is missing.</summary>
    public bool IsTrusted(ObjectId id, CancellationToken cancellationToken) =>
        FindType(id) is { } type && IsTrusted(id, type, cancellationToken);

    /// <summary>Creates what checks a pack before <see cref="Accept"/>.</summary>
    /// <param name="pack">The pack.</param>
    /// <param name="shallow">The commits whose parents are not needed.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public ConnectivityChecker CreateChecker(ReceivedPack? pack, IReadOnlySet<ObjectId> shallow, CancellationToken cancellationToken) =>
        new(this, pack, shallow, (id, type) => IsTrusted(id, type, cancellationToken));

    /// <summary>Adds a pack that was checked, and changes the limits of the history.</summary>
    /// <param name="pack">The pack, which now belongs to this object.</param>
    /// <param name="needed">The objects of the pack that are needed. The others stay unknown.</param>
    /// <param name="shallow">The commits whose parents are not needed.</param>
    public void Accept(IReceivedPack pack, IReadOnlySet<ObjectId> needed, IReadOnlySet<ObjectId> shallow)
    {
        _packs.Add((pack, needed));
        Shallow = shallow;
    }

    /// <summary>Adds everything to the repository.</summary>
    /// <param name="keepsPacks">Whether a repository on the disk must keep the packs, even small ones.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>What remains to be done, to dispose of once the references are changed.</returns>
    public async ValueTask<IObjectAddition> AddToRepositoryAsync(bool keepsPacks, CancellationToken cancellationToken)
    {
        var addition = await store.AddAsync(new NewObjects(_packs, _oldShallow, Shallow, keepsPacks), cancellationToken).ConfigureAwait(false);
        _packs.Clear();
        return addition;
    }

    /// <summary>Abandons what was not added to the repository, which stays open.</summary>
    public void Dispose()
    {
        foreach (var (pack, _) in _packs)
        {
            pack.Dispose();
        }

        _packs.Clear();
    }

    private ReceivedPack? FindPack(ObjectId id)
    {
        foreach (var (pack, needed) in _packs)
        {
            if (needed.Contains(id))
            {
                return pack.Content;
            }
        }

        return null;
    }

    private bool IsTrusted(ObjectId id, GitObjectType type, CancellationToken cancellationToken) =>
        type == GitObjectType.Blob
        || store.IsComplete
        || FindPack(id) is not null
        || (type == GitObjectType.Commit && _reachable.Contains(id, cancellationToken));
}
