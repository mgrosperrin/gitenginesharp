namespace GitEngineSharp;

/// <summary>A name that designates an object: a branch, a tag or "HEAD".</summary>
public sealed class GitReference
{
    internal GitReference(GitPath name, ObjectId? targetId, GitPath? symbolicTarget)
    {
        Name = name;
        TargetId = targetId;
        SymbolicTarget = symbolicTarget;
    }

    /// <summary>The full name, such as "refs/heads/main".</summary>
    public GitPath Name { get; }

    /// <summary>
    /// The object, after following symbolic references. Null if the branch does not exist yet, as "HEAD" in an empty repository.
    /// </summary>
    public ObjectId? TargetId { get; }

    /// <summary>The name of the reference to which this one points, or null if it directly designates an object.</summary>
    public GitPath? SymbolicTarget { get; }

    /// <inheritdoc/>
    public override string ToString() => SymbolicTarget is { } target ? $"{Name} -> {target}" : $"{Name} {TargetId}";
}
