namespace GitEngineSharp;

/// <summary>What happened to a file, compared with an earlier state.</summary>
public enum GitFileStatus
{
    /// <summary>Nothing changed.</summary>
    Unchanged,

    /// <summary>The file is new.</summary>
    Added,

    /// <summary>The content changed, or whether the file is executable. For a submodule, its current commit changed.</summary>
    Modified,

    /// <summary>The file was replaced by something else: a symbolic link, a submodule or the reverse.</summary>
    TypeChanged,

    /// <summary>The file no longer exists.</summary>
    Deleted,

    /// <summary>A merge left the file in conflict: see <see cref="GitStatusEntry.Conflict"/>.</summary>
    Conflicted,

    /// <summary>The file, or all that a directory contains, was never added.</summary>
    Untracked,

    /// <summary>The same, but the rules of the ".gitignore" files ignore it.</summary>
    Ignored,

    /// <summary>
    /// The current commit of the submodule is the expected one, but whether its files changed was not examined: this library cannot do it yet.
    /// </summary>
    NotExamined,
}
