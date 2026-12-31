namespace GitEngineSharp;

/// <summary>A way to solve all the conflicts of a merge. Changes that are not in conflict are kept from both sides.</summary>
public enum GitConflictResolution
{
    /// <summary>Keeps our version. Same as "git merge-file --ours".</summary>
    Ours,

    /// <summary>Keeps their version. Same as "git merge-file --theirs".</summary>
    Theirs,

    /// <summary>
    /// Keeps our version, then theirs, once reduced to what differs. Same as "git merge-file --union". A few lines that both
    /// versions have in common inside a conflict, or between two close ones, are then written twice.
    /// </summary>
    Union,
}
