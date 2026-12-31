namespace GitEngineSharp;

/// <summary>The operations that are started but not finished in a working tree. Several are possible, such as a merge during a bisection.</summary>
[Flags]
public enum GitOperations
{
    /// <summary>Nothing is in progress.</summary>
    None = 0,

    /// <summary>"git merge".</summary>
    Merge = 1,

    /// <summary>"git rebase".</summary>
    Rebase = 2,

    /// <summary>"git cherry-pick".</summary>
    CherryPick = 4,

    /// <summary>"git revert".</summary>
    Revert = 8,

    /// <summary>"git bisect".</summary>
    Bisect = 16,

    /// <summary>"git am", which applies patches received by email.</summary>
    ApplyMailbox = 32,
}
