namespace GitEngineSharp;

/// <summary>The result of a push that the server answered.</summary>
public sealed class GitPushResult
{
    internal GitPushResult(GitPushStatus status, ObjectId? targetId, string? reason = null, IReadOnlyList<string>? serverMessages = null)
    {
        Status = status;
        TargetId = targetId;
        Reason = reason;
        ServerMessages = serverMessages ?? [];
    }

    /// <summary>What became of the push.</summary>
    public GitPushStatus Status { get; }

    /// <summary>
    /// The commit or the annotated tag to which the branch or tag points, as far as this push knows. Null if it does not exist,
    /// or if the server refused the push or did something else.
    /// </summary>
    public ObjectId? TargetId { get; }

    /// <summary>Why the branch or tag does not have the requested value, or null if it does. It can come from the server, and is safe to show.</summary>
    public string? Reason { get; }

    /// <summary>What the server said for humans, line by line, such as the output of its hooks. Safe to show.</summary>
    public IReadOnlyList<string> ServerMessages { get; }

    /// <summary>
    /// Why the local reference that follows the branch, such as "refs/remotes/origin/main", could not be changed after the push of a
    /// repository, or null. The next fetch will change it.
    /// </summary>
    public string? TrackingFailure { get; private init; }

    internal GitPushResult WithTrackingFailure(string? reason) => new(Status, TargetId, Reason, ServerMessages) { TrackingFailure = reason };
}
