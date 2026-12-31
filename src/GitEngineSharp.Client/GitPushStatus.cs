namespace GitEngineSharp;

/// <summary>What became of a push.</summary>
public enum GitPushStatus
{
    /// <summary>The server refused the push, for the reason it gives. The branch was not changed by this push.</summary>
    Rejected,

    /// <summary>The branch had already changed since it was read. Nothing was sent. Read it again and build a new commit.</summary>
    BranchMoved,

    /// <summary>The branch now points to the commit.</summary>
    Updated,

    /// <summary>The branch already pointed to the commit. Nothing was sent.</summary>
    AlreadyUpToDate,

    /// <summary>
    /// The server accepted the push but did something else than what was requested, for example creating a change to review.
    /// The reason says what. The branch may not have changed.
    /// </summary>
    AcceptedDifferently,
}
