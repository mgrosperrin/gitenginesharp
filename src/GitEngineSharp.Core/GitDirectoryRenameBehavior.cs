namespace GitEngineSharp;

/// <summary>
/// What a merge does when a side has renamed a directory and the other one has added files to it, as the setting "merge.directoryRenames"
/// selects. A directory is renamed when it no longer exists and most of its files are now in another one.
/// </summary>
public enum GitDirectoryRenameBehavior
{
    /// <summary>The files are written in the new directory, but this is a conflict: someone must confirm. This is the default of Git.</summary>
    Conflict,

    /// <summary>The files are written in the new directory. See <see cref="GitTreeMerge.RelocatedFiles"/>.</summary>
    Follow,

    /// <summary>The files stay in the directory where they were added.</summary>
    Ignore,
}
