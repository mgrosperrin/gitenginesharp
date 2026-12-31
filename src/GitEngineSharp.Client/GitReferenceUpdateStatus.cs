namespace GitEngineSharp;

/// <summary>What became of a reference during a fetch.</summary>
public enum GitReferenceUpdateStatus
{
    /// <summary>The reference was not changed, although the server has another value: see <see cref="GitReferenceUpdate.Reason"/>.</summary>
    Rejected,

    /// <summary>The reference did not exist.</summary>
    Created,

    /// <summary>The reference has another value. The old one is not necessarily in its history.</summary>
    Updated,

    /// <summary>The reference no longer exists on the server.</summary>
    Deleted,
}
