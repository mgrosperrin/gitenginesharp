using GitEngineSharp.Objects;

namespace GitEngineSharp;

/// <summary>An immutable Git object, with the exact bytes that its ID identifies.</summary>
public abstract class GitObject
{
    private protected GitObject(GitObjectType type, ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm)
    {
        Type = type;
        Content = content;
        Id = ObjectHeader.ComputeId(type, content.Span, algorithm);
    }

    /// <summary>The ID of the object.</summary>
    public ObjectId Id { get; }

    /// <summary>The type of the object.</summary>
    public GitObjectType Type { get; }

    /// <summary>The serialized object, without the header that Git adds to compute the ID.</summary>
    public ReadOnlyMemory<byte> Content { get; }

    /// <inheritdoc/>
    public override string ToString() => $"{Type} {Id}";
}
