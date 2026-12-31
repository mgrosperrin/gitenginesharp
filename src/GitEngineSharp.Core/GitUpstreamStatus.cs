namespace GitEngineSharp;

/// <summary>The branch that the current one follows, as the configuration defines it, and how far each one is from the other.</summary>
public sealed class GitUpstreamStatus
{
    internal GitUpstreamStatus(GitPath name, ObjectId? targetId, int? aheadBy, int? behindBy) =>
        (Name, TargetId, AheadBy, BehindBy) = (name, targetId, aheadBy, behindBy);

    /// <summary>The full name, such as "refs/remotes/origin/main".</summary>
    public GitPath Name { get; }

    /// <summary>The last known commit of this branch, or null if the reference does not exist, for example because the branch was deleted.</summary>
    public ObjectId? TargetId { get; }

    /// <summary>
    /// The number of commits that only the current branch has. Null if one of the two branches has no commit, or if the history is truncated
    /// and what is missing could change the number.
    /// </summary>
    public int? AheadBy { get; }

    /// <summary>The number of commits that only the upstream branch has, or null in the same cases.</summary>
    public int? BehindBy { get; }
}
