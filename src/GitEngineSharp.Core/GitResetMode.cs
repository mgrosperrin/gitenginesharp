namespace GitEngineSharp;

/// <summary>What <see cref="GitRepository.ResetAsync"/> changes besides the current branch.</summary>
public enum GitResetMode
{
    /// <summary>The index becomes that of the commit. The files do not change, like "git reset --mixed".</summary>
    Mixed,

    /// <summary>Nothing else: the differences between the two commits become staged changes, like "git reset --soft".</summary>
    Soft,

    /// <summary>
    /// The index and the tracked files, like "git reset --hard". <b>All the changes that are not in a commit are lost</b>, and so are the
    /// untracked files and directories that are at the place of files of the commit, even if they contain another repository.
    /// </summary>
    Hard,

    /// <summary>
    /// The index, and the files that differ between the two commits, like "git reset --keep". Fails if one of these files has changes. The
    /// other changes are kept, but are no longer staged.
    /// </summary>
    Keep,
}
