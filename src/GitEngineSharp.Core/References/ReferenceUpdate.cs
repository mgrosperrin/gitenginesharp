namespace GitEngineSharp.References;

/// <summary>A change to a reference.</summary>
/// <param name="Name">The full name, such as "refs/heads/main" or "HEAD".</param>
/// <param name="NewValue">The new content, or null to delete the reference.</param>
internal sealed record ReferenceUpdate(GitPath Name, ReferenceValue? NewValue)
{
    /// <summary>
    /// What the reference must contain for the change to be made, or null to accept anything. The null ID means that the reference must not
    /// exist. An ID is compared with the object that the reference designates, even through other references.
    /// </summary>
    public ReferenceValue? Expected { get; init; }

    /// <summary>
    /// Whether to change the reference that a symbolic one designates, as a commit does with "HEAD". Without effect if the new content is
    /// itself the name of a reference: the symbolic reference is then always replaced.
    /// </summary>
    public bool FollowsSymbolic { get; init; } = true;

    /// <summary>
    /// The reason to write in the log, or null. Like Git, a new symbolic target is only written in the log if there is a reason.
    /// </summary>
    public string? Message { get; init; }
}
