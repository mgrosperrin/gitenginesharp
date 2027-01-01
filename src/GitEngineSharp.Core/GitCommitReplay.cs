using GitEngineSharp.Replaying;

namespace GitEngineSharp;

/// <summary>The result of a cherry-pick or of a revert. Nothing is written to the repository.</summary>
public sealed class GitCommitReplay
{
    private readonly ReplayedCommit _template;

    internal GitCommitReplay(GitReplayStatus status, GitTreeMerge merge, ReplayedCommit template)
    {
        _template = template;
        Status = status;
        Merge = merge;
        Commit = status == GitReplayStatus.Created ? template.Create(merge.TreeId) : null;
    }

    /// <summary>Whether there is a new commit and, if not, why.</summary>
    public GitReplayStatus Status { get; }

    /// <summary>
    /// The new commit, or null if <see cref="Status"/> is not <see cref="GitReplayStatus.Created"/>. To send it to a server that has its parent,
    /// push it with the tree of <see cref="Merge"/>.
    /// </summary>
    public GitCommit? Commit { get; }

    /// <summary>The merge that applied the changes: its tree, with the objects that the repository may not have, and its conflicts.</summary>
    public GitTreeMerge Merge { get; }

    /// <summary>
    /// Creates the commit with another tree: once the conflicts are solved, or to change the result. With the tree of <see cref="Merge"/>, this also
    /// creates a commit that changes nothing, like "git cherry-pick --keep-redundant-commits".
    /// </summary>
    /// <param name="treeId">The root directory. Its presence in the repository is not checked.</param>
    /// <returns>The commit, with the same parent, author and message. An identity that is not in the options is read again, with the current date.</returns>
    /// <remarks>After a conflict, "git cherry-pick --continue" also removes the lines of the message that start with "#". They are kept here.</remarks>
    /// <exception cref="ArgumentException">The ID is null or uses another hash algorithm.</exception>
    /// <exception cref="GitException">The committer or the author is not known.</exception>
    public GitCommit CreateCommit(ObjectId treeId) => _template.Create(treeId);
}
