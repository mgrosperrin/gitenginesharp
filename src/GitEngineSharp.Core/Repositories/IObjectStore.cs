using GitEngineSharp.Objects;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>The objects of a repository, in memory or on the disk. Several threads can read them.</summary>
internal interface IObjectStore : IDisposable
{
    GitHashAlgorithm Algorithm { get; }

    /// <summary>The commits whose parents are treated as if they did not exist. Replaced as a whole, never changed.</summary>
    IReadOnlySet<ObjectId> Shallow { get; }

    /// <summary>The type of an object, or null if it is not there.</summary>
    /// <exception cref="GitInvalidDataException">The object is corrupted.</exception>
    GitObjectType? FindType(ObjectId id);

    /// <summary>The announced size of an object, or null if it is not there. The content is not read: only reading it confirms the size.</summary>
    /// <exception cref="GitInvalidDataException">The object is corrupted.</exception>
    long? FindLength(ObjectId id);

    /// <summary>Reads an object, or returns null if it is not there. Whether the content matches the ID is not checked.</summary>
    /// <exception cref="GitInvalidDataException">The object is corrupted, or is too large to be held in memory.</exception>
    PackObject? Read(ObjectId id, CancellationToken cancellationToken);

    /// <summary>Follows annotated tags up to what they designate. A cycle is impossible: an ID depends on what it designates.</summary>
    ObjectId Peel(ObjectId id, CancellationToken cancellationToken)
    {
        while (FindType(id) == GitObjectType.Tag)
        {
            id = TagFormat.ReadTarget(Read(id, cancellationToken)!.Value.Content.Span, Algorithm).Id;
        }

        return id;
    }
}
