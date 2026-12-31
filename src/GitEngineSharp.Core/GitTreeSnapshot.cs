using GitEngineSharp.Objects;

namespace GitEngineSharp;

/// <summary>A complete tree made by a <see cref="GitTreeBuilder"/>, with the new objects it needs.</summary>
public sealed class GitTreeSnapshot
{
    internal GitTreeSnapshot(GitTree root, IReadOnlyCollection<ObjectSource> objects, bool isUnchanged)
    {
        Root = root;
        Objects = objects;
        IsUnchanged = isUnchanged;
    }

    /// <summary>The ID of the root directory.</summary>
    public ObjectId Id => Root.Id;

    /// <summary>The root directory.</summary>
    public GitTree Root { get; }

    /// <summary>
    /// Whether the tree is that of the commit from which the builder was created. A new commit would then change nothing. Always false
    /// for a builder that was created empty.
    /// </summary>
    public bool IsUnchanged { get; }

    /// <summary>The number of distinct trees and blobs that were created, without those of the original commit.</summary>
    public int ObjectCount => Objects.Count;

    /// <summary>The trees and blobs that were created, each of them once.</summary>
    internal IReadOnlyCollection<ObjectSource> Objects { get; }
}
