namespace GitEngineSharp;

/// <summary>What a cherry-pick or a revert has given.</summary>
public enum GitReplayStatus
{
    /// <summary>A new commit: <see cref="GitCommitReplay.Commit"/>.</summary>
    Created,

    /// <summary>No commit: someone must first solve the conflicts of <see cref="GitCommitReplay.Merge"/>.</summary>
    Conflicts,

    /// <summary>No commit, because it would change nothing: the changes are already there, or the original commit has none.</summary>
    Unchanged,
}
