namespace GitEngineSharp;

/// <summary>What each side of a merge did to a file in conflict. "Us" is the current branch, except during a rebase.</summary>
public enum GitConflictKind
{
    /// <summary>There is no conflict.</summary>
    None,

    /// <summary>Both sides deleted the file, usually because each gave it another name.</summary>
    BothDeleted,

    /// <summary>Only our side has the file, which is new.</summary>
    AddedByUs,

    /// <summary>The other side deleted the file, and ours changed it.</summary>
    DeletedByThem,

    /// <summary>Only the other side has the file, which is new.</summary>
    AddedByThem,

    /// <summary>Our side deleted the file, and the other changed it.</summary>
    DeletedByUs,

    /// <summary>Both sides added the file, with different contents.</summary>
    BothAdded,

    /// <summary>Both sides changed the file.</summary>
    BothModified,
}
