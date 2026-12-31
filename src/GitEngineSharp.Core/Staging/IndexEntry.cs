namespace GitEngineSharp.Staging;

/// <summary>An entry of the index: a path and what the next commit will contain there. In a conflict, a path has several entries.</summary>
/// <param name="Path">The full path.</param>
/// <param name="Mode">What the entry is. Never a directory.</param>
/// <param name="Id">The blob or, for a submodule, the commit.</param>
internal sealed record IndexEntry(GitPath Path, GitFileMode Mode, ObjectId Id)
{
    /// <summary>Zero, or for a conflict: 1 for the common ancestor, 2 for our side, 3 for the other side.</summary>
    public int Stage { get; init; }

    /// <summary>The properties of the file that has this content, or zeros if none is known.</summary>
    public FileStamp Stamp { get; init; }

    /// <summary>
    /// Whether the content was compared with the file after the index was read. Otherwise, the properties can be too recent to be conclusive.
    /// To reuse properties, copy the whole entry, and not only <see cref="Stamp"/>.
    /// </summary>
    public bool IsStampVerified { get; init; } = true;

    /// <summary>Whether the user has promised not to change the file: "git update-index --assume-unchanged".</summary>
    public bool IsAssumedValid { get; init; }

    /// <summary>Whether the file must not be in the working tree: "git update-index --skip-worktree".</summary>
    public bool IsSkippedInWorkTree { get; init; }

    /// <summary>Whether only the path was added, without any content: "git add --intent-to-add".</summary>
    public bool IsIntentToAdd { get; init; }
}
