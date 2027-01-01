namespace GitEngineSharp;

/// <summary>A reason why a merge needs a decision. A file can have several ones, and some concern several files.</summary>
public sealed class GitTreeConflict
{
    internal GitTreeConflict(GitTreeConflictKind kind, GitPath path, IReadOnlyList<GitPath> otherPaths, string message)
    {
        Kind = kind;
        Path = path;
        OtherPaths = otherPaths;
        Message = message;
    }

    /// <summary>What happened.</summary>
    public GitTreeConflictKind Kind { get; }

    /// <summary>The file concerned, or the directory for <see cref="GitTreeConflictKind.DirectorySplit"/>.</summary>
    public GitPath Path { get; }

    /// <summary>
    /// The other paths concerned: the new ones for a file that was renamed or moved, or the original ones if several files would go to
    /// <see cref="Path"/>.
    /// </summary>
    public IReadOnlyList<GitPath> OtherPaths { get; }

    /// <summary>A sentence for a person. It can change in a future version. Control characters of the paths are replaced.</summary>
    public string Message { get; }

    /// <inheritdoc/>
    public override string ToString() => Message;
}
