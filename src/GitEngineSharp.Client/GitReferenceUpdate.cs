namespace GitEngineSharp;

/// <summary>A change of a local reference, or its refusal.</summary>
public sealed class GitReferenceUpdate
{
    internal GitReferenceUpdate(GitPath name, ObjectId? oldId, ObjectId? newId, GitReferenceUpdateStatus status, string? reason = null)
    {
        Name = name;
        OldId = oldId;
        NewId = newId;
        Status = status;
        Reason = reason;
    }

    /// <summary>The name in the local repository, such as "refs/remotes/origin/main".</summary>
    public GitPath Name { get; }

    /// <summary>The previous value, or null if the reference did not exist.</summary>
    public ObjectId? OldId { get; }

    /// <summary>The value on the server, or null if the reference does not exist there.</summary>
    public ObjectId? NewId { get; }

    /// <summary>What became of the reference.</summary>
    public GitReferenceUpdateStatus Status { get; }

    /// <summary>Why the change was rejected, or null.</summary>
    public string? Reason { get; }
}
