namespace GitEngineSharp;

/// <summary>Which commits to list, and how.</summary>
public sealed class GitHistoryOptions
{
    /// <summary>
    /// Commits or annotated tags to leave out, with all their history: "git log main ^v1.0". If the dates of some commits are wrong, Git
    /// can list some of these commits nevertheless. This library looks further to avoid it, but not without limit.
    /// </summary>
    public IReadOnlyCollection<ObjectId> Excluded { get; init; } = [];

    /// <summary>The order of the commits.</summary>
    public GitHistoryOrder Order { get; init; }

    /// <summary>Whether to follow only the first parent of merges: the history of the branch itself, without that of the merged ones.</summary>
    public bool FirstParentOnly { get; init; }

    /// <summary>
    /// Files or directories, or nothing to list all the commits. Only commits that change one of them are listed, and as in Git, if a
    /// merge took them as they were in one of its parents, the other parents are not followed. Special characters have no meaning.
    /// </summary>
    public IReadOnlyCollection<GitPath> Paths { get; init; } = [];

    /// <summary>
    /// Whether to accept an incomplete result if the history of the repository is truncated, as "git log" does. By default,
    /// <see cref="GitTruncatedHistoryException"/> is thrown where a commit is missing.
    /// </summary>
    public bool AllowTruncatedHistory { get; init; }
}
