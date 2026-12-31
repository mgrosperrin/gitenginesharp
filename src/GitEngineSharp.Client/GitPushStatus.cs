namespace GitEngineSharp;

/// <summary>What became of a push.</summary>
public enum GitPushStatus
{
    /// <summary>The server refused the push, for the reason it gives. The branch or tag was not changed by this push.</summary>
    Rejected,

    /// <summary>
    /// The branch or tag does not have the expected value, and was left as it is. If a branch has changed since it was read, read it
    /// again and build a new commit. After a <see cref="GitPushOutcomeUnknownException"/>, first check that the new history does not
    /// already contain the commit.
    /// </summary>
    ReferenceMoved,

    /// <summary>The branch or tag now has the requested value, or no longer exists if a deletion was requested.</summary>
    Updated,

    /// <summary>The branch or tag already has the requested value, without this push.</summary>
    AlreadyUpToDate,

    /// <summary>
    /// The server accepted the push but did something else than what was requested, for example creating a change to review.
    /// The reason says what. The branch or tag may not have changed.
    /// </summary>
    AcceptedDifferently,
}
