using GitEngineSharp.Objects;
using GitEngineSharp.Replaying;

namespace GitEngineSharp;

/// <summary>The result of a rebase, complete or stopped by a conflict. Nothing is written to the repository.</summary>
/// <remarks><see cref="Continue"/> reads the repository, which must still be open.</remarks>
public sealed class GitRebase
{
    private readonly RebaseRunner _runner;

    internal GitRebase(RebaseRunner runner, GitRebaseStep? stoppedStep, GitTreeMerge? merge)
    {
        _runner = runner;
        StoppedStep = stoppedStep;
        Merge = merge;
        TipId = runner.TipId;
        Commits = [.. runner.Commits];
        EmptiedIds = [.. runner.EmptiedIds];
    }

    /// <summary>Whether all the commits were applied. If not, someone must solve the conflicts of <see cref="Merge"/>.</summary>
    public bool IsComplete => Merge is null;

    /// <summary>The last commit: the new value of the branch if the rebase is complete. It can be a commit that already existed.</summary>
    public ObjectId TipId { get; }

    /// <summary>
    /// The new commits, the oldest one first. As in Git, the first commits of the plan are kept as they are if they already have the right parent: they
    /// are not in this list.
    /// </summary>
    public IReadOnlyList<GitCommit> Commits { get; }

    /// <summary>The commits that were left out because they would no longer change anything. Those that never changed anything are kept.</summary>
    public IReadOnlyList<ObjectId> EmptiedIds { get; }

    /// <summary>The step that has conflicts, or null if the rebase is complete.</summary>
    public GitRebaseStep? StoppedStep { get; }

    /// <summary>The merge that has conflicts, or null if the rebase is complete.</summary>
    public GitTreeMerge? Merge { get; }

    /// <summary>The objects that the server may lack, each of them once.</summary>
    internal IReadOnlyCollection<ObjectSource> Objects => _runner.Objects;

    /// <summary>
    /// Continues after a conflict, until the end or the next conflict, like "git rebase --continue". If the tree is that of the previous commit, the
    /// commit is left out.
    /// </summary>
    /// <param name="tree">The tree without the conflicts, usually made with <see cref="GitTreeBuilder.FromMerge"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The new result. This one does not change: it can be used again with another tree.</returns>
    /// <remarks>
    /// As when Git opens the message in an editor, its superfluous spaces and its lines that start with "#" are removed, unless "commit.cleanup" says
    /// otherwise. <see cref="GitRebaseStep.Message"/> keeps them.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The rebase is complete.</exception>
    /// <exception cref="ArgumentException">The tree uses another hash algorithm, or has a file that was added as a stream.</exception>
    /// <exception cref="GitException">As for <see cref="GitRepository.Rebase"/>.</exception>
    public GitRebase Continue(GitTreeSnapshot tree, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (Merge is null)
        {
            throw new InvalidOperationException("The rebase is complete.");
        }

        if (tree.Id.Algorithm != TipId.Algorithm || tree.Objects.Any(o => o.Memory is null))
        {
            throw new ArgumentException("The tree uses another hash algorithm, or has a file that is not in memory.", nameof(tree));
        }

        return _runner.Continue(Merge, tree, cancellationToken);
    }
}
