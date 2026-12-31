using System.IO.Pipelines;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>The objects of a repository, to which those of a server can be added.</summary>
internal interface IRepositoryObjects : IObjectStore
{
    /// <summary>
    /// Whether all that an object needs is always there too. On the disk, this is only sure for what the references designate: another program
    /// can have been interrupted, or can have received objects that it did not check.
    /// </summary>
    bool IsComplete { get; }

    /// <summary>Receives a pack, without making its objects available yet.</summary>
    /// <param name="input">The pack.</param>
    /// <param name="maxLength">The largest pack to accept, in bytes.</param>
    /// <param name="findBase">Gives the objects that the server knows to be there, and from which others are deduced.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The pack, to dispose of unless it is added.</returns>
    /// <exception cref="GitInvalidDataException">The pack is malformed or incomplete, or exceeds a limit.</exception>
    ValueTask<IReceivedPack> ReceiveAsync(PipeReader input, long maxLength, ExternalObjectReader findBase, CancellationToken cancellationToken);

    /// <summary>Makes objects available. The limits of the history are only changed by the result.</summary>
    /// <returns>What remains to be done, to dispose of once the references are changed.</returns>
    /// <exception cref="GitException">Another program has changed the limits of the history, or is changing them.</exception>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    ValueTask<IObjectAddition> AddAsync(NewObjects objects, CancellationToken cancellationToken);
}

/// <summary>A pack whose objects do not belong to the repository yet.</summary>
internal interface IReceivedPack : IDisposable
{
    /// <summary>The objects.</summary>
    ReceivedPack Content { get; }
}

/// <summary>Objects to add to a repository, whose dependencies were checked.</summary>
/// <param name="Packs">The packs, with the objects that are needed. They belong to the repository as soon as they are added.</param>
/// <param name="OldShallow">The limits of the history when it was checked.</param>
/// <param name="NewShallow">The new limits of the history.</param>
/// <param name="KeepsPacks">Whether a repository on the disk must keep the packs, even small ones, as Git does for a clone.</param>
internal sealed record NewObjects(
    IReadOnlyList<(IReceivedPack Pack, IReadOnlySet<ObjectId> Needed)> Packs,
    IReadOnlySet<ObjectId> OldShallow,
    IReadOnlySet<ObjectId> NewShallow,
    bool KeepsPacks);

/// <summary>Objects that were just added, but that no reference designates yet. They are protected from "git gc" until this is disposed.</summary>
internal interface IObjectAddition : IDisposable
{
    /// <summary>Changes the limits of the history. To call when nothing prevents the references from being changed any more.</summary>
    void ApplyShallow();
}
