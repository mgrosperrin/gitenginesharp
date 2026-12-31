using GitEngineSharp.Objects;

namespace GitEngineSharp;

/// <summary>A complete tree made by a <see cref="GitTreeBuilder"/>, with the new objects it needs.</summary>
public sealed class GitTreeSnapshot
{
    internal GitTreeSnapshot(GitTree root, IReadOnlyCollection<ObjectSource> objects)
    {
        Root = root;
        Objects = objects;
    }

    /// <summary>The ID of the root directory.</summary>
    public ObjectId Id => Root.Id;

    /// <summary>The root directory.</summary>
    public GitTree Root { get; }

    /// <summary>The number of distinct trees and blobs that were created.</summary>
    public int ObjectCount => Objects.Count;

    /// <summary>The trees and blobs that were created, each of them once.</summary>
    internal IReadOnlyCollection<ObjectSource> Objects { get; }
}
