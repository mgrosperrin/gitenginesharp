namespace GitEngineSharp;

/// <summary>What to restore, and from where.</summary>
public sealed record GitRestoreOptions
{
    /// <summary>
    /// The commit, annotated tag or tree that has the contents, like "git restore --source". By default, this is the current commit if the
    /// index is restored, or the index itself otherwise.
    /// </summary>
    public ObjectId? SourceId { get; init; }

    /// <summary>Whether to restore the index, like "git restore --staged".</summary>
    public bool RestoresIndex { get; init; }

    /// <summary>Whether to restore the files of the working directory, like "git restore --worktree".</summary>
    public bool RestoresFiles { get; init; } = true;
}
