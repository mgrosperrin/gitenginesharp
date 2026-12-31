namespace GitEngineSharp;

/// <summary>A path of the working tree that is not in the same state everywhere, or is not tracked.</summary>
public sealed record GitStatusEntry
{
    internal GitStatusEntry(GitPath path) => Path = path;

    /// <summary>The path from the root of the working tree. That of an untracked or ignored directory ends with "/".</summary>
    public GitPath Path { get; }

    /// <summary>What the index, and thus the next commit, changes compared with the last commit.</summary>
    public GitFileStatus IndexStatus { get; internal init; }

    /// <summary>What the working tree changes compared with the index.</summary>
    public GitFileStatus WorkingTreeStatus { get; internal init; }

    /// <summary>The kind of conflict, or <see cref="GitConflictKind.None"/>.</summary>
    public GitConflictKind Conflict { get; internal init; }

    /// <summary>What the last commit has, or <see cref="GitFileMode.None"/>. Not given for a conflict.</summary>
    public GitFileMode HeadMode { get; internal init; }

    /// <summary>What the index has, or <see cref="GitFileMode.None"/>. Not given for a conflict.</summary>
    public GitFileMode IndexMode { get; internal init; }

    /// <summary>What the working tree has, or <see cref="GitFileMode.None"/>. Not given for an untracked or ignored path.</summary>
    public GitFileMode WorkingTreeMode { get; internal init; }

    /// <summary>The blob or the submodule commit in the last commit, or null. Not given for a conflict.</summary>
    public ObjectId? HeadId { get; internal init; }

    /// <summary>The blob or the submodule commit in the index, or null. Not given for a conflict.</summary>
    public ObjectId? IndexId { get; internal init; }

    /// <inheritdoc/>
    public override string ToString() => $"{IndexStatus}, {WorkingTreeStatus}: {UntrustedText.Neutralize(Path.ToString())}";
}
