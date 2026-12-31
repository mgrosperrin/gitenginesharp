namespace GitEngineSharp;

/// <summary>The result of a push that the server answered.</summary>
public sealed class GitPushResult
{
    internal GitPushResult(GitPushStatus status, ObjectId? commitId, string? reason = null, IReadOnlyList<string>? serverMessages = null)
    {
        Status = status;
        CommitId = commitId;
        Reason = reason;
        ServerMessages = serverMessages ?? [];
    }

    /// <summary>What became of the push.</summary>
    public GitPushStatus Status { get; }

    /// <summary>
    /// The commit to which the branch points, as far as this push knows. Null if the branch does not exist,
    /// or if the server refused the push or did something else.
    /// </summary>
    public ObjectId? CommitId { get; }

    /// <summary>Why the branch does not point to the commit, or null if it does. It can come from the server, and is safe to show.</summary>
    public string? Reason { get; }

    /// <summary>What the server said for humans, line by line, such as the output of its hooks. Safe to show.</summary>
    public IReadOnlyList<string> ServerMessages { get; }
}
