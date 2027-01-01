using GitEngineSharp.Features;
using GitEngineSharp.Replaying;

namespace GitEngineSharp;

/// <content>Applies or undoes commits without a working tree.</content>
public sealed partial class GitRepository
{
    /// <summary>
    /// Whether <see cref="CherryPick"/> can work. False in the same cases as <see cref="IsMergeTreesSupported"/>, or if the configuration asks for a
    /// signature or for another encoding than UTF-8. Neither the files nor the commits are examined: a file can still need an external program, and a
    /// commit can have an encoding that is not supported. <see cref="GitReplayOptions.RecordsOrigin"/> has other conditions.
    /// </summary>
    public bool IsCherryPickSupported => IsSupported(CheckReplay);

    /// <summary>
    /// Whether <see cref="Revert"/> can work. False in the same cases as <see cref="IsCherryPickSupported"/>, or if "revert.reference" is true: Git
    /// then leaves the title to the user, and <see cref="GitReplayOptions.Message"/> must give the message.
    /// </summary>
    public bool IsRevertSupported => IsSupported(() => CheckRevert(null));

    /// <summary>
    /// Applies the changes of a commit to another one, like "git cherry-pick". Nothing is written to the repository, no branch moves, no hook is run,
    /// and no working tree is needed.
    /// </summary>
    /// <param name="commitId">The commit to apply, or an annotated tag. It can be a first commit: all its files are then new.</param>
    /// <param name="ontoId">The commit that receives the changes, or an annotated tag. It is the parent of the new commit.</param>
    /// <param name="options">How to do it, or null for the default choices of Git.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The new commit, or why there is none. A conflict is a result, not an exception.</returns>
    /// <remarks>
    /// The new commit has the same ID as with Git. It keeps the author, the date and the message, which is converted to UTF-8. It does not keep the
    /// signature of the original commit, which would no longer be valid, nor its other additional headers: the new commit is not signed. As with
    /// "git cherry-pick --allow-empty-message", an empty message is accepted.
    /// </remarks>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsCherryPickSupported"/> is false, or an external program should merge a file. This is only known once a file needs it, but
    /// nothing was changed. Also if the commit has an encoding that may not be converted exactly like Git, such as Shift_JIS, or if the
    /// configuration changes what <see cref="GitReplayOptions.RecordsOrigin"/> does.
    /// </exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated after the commit: its changes are not known.</exception>
    /// <exception cref="GitException">
    /// The commit is a merge and <see cref="GitReplayOptions.Mainline"/> is null, it does not have this parent, its author or its message cannot be
    /// copied, the committer is not known, an ID does not designate a commit, or the merge is not possible.
    /// </exception>
    /// <exception cref="ArgumentException">An identity of the options cannot be written, or the message is invalid Unicode.</exception>
    public GitCommitReplay CherryPick(
        ObjectId commitId, ObjectId ontoId, GitReplayOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new GitReplayOptions();
        var support = CheckReplay();
        if (options.RecordsOrigin)
        {
            CheckFooter(support);
        }

        support.ThrowIfUnsupported();
        return new CommitReplayer(this, options).CherryPick(commitId, ontoId, cancellationToken);
    }

    /// <summary>
    /// Undoes the changes of a commit in another one, usually one of its descendants, like "git revert". Nothing is written to the repository, no
    /// branch moves, no hook is run, and no working tree is needed.
    /// </summary>
    /// <param name="commitId">The commit to undo, or an annotated tag. If it is a first commit, all its files are deleted.</param>
    /// <param name="ontoId">The commit in which to undo it, or an annotated tag. It is the parent of the new commit.</param>
    /// <param name="options">How to do it, or null for the default choices of Git.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The new commit, or why there is none. A conflict is a result, not an exception.</returns>
    /// <remarks>
    /// The new commit has the same ID as with Git 2.43 and later, with its message: "Revert" and the title, or "Reapply" if the commit is itself a
    /// revert. It is not signed.
    /// </remarks>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsRevertSupported"/> is false, or an external program should merge a file. This is only known once a file needs it, but nothing
    /// was changed. Also if the commit has an encoding that may not be converted exactly like Git, such as Shift_JIS.
    /// </exception>
    /// <exception cref="GitTruncatedHistoryException">The history is truncated after the commit: its changes are not known.</exception>
    /// <exception cref="GitException">
    /// The commit is a merge and <see cref="GitReplayOptions.Mainline"/> is null, it does not have this parent, its title cannot be copied, the
    /// author or the committer is not known, an ID does not designate a commit, or the merge is not possible.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="GitReplayOptions.RecordsOrigin"/> is true, an identity of the options cannot be written, or the message is invalid Unicode.
    /// </exception>
    public GitCommitReplay Revert(
        ObjectId commitId, ObjectId ontoId, GitReplayOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new GitReplayOptions();
        if (options.RecordsOrigin)
        {
            throw new ArgumentException("Only a cherry-pick can record its origin: the message of a revert already gives the commit.", nameof(options));
        }

        CheckRevert(options.Message).ThrowIfUnsupported();
        return new CommitReplayer(this, options).Revert(commitId, ontoId, cancellationToken);
    }

    private OperationSupport CheckReplay()
    {
        var support = CheckMerge();
        if (Configuration is { } configuration)
        {
            IndexChangeSupport.CheckCommitSettings(configuration, support);
        }

        return support;
    }

    /// <summary>Records the settings that change which lines at the end of a message belong together: a new one may need an empty line before it.</summary>
    private void CheckFooter(OperationSupport support)
    {
        foreach (var entry in Configuration?.Entries ?? [])
        {
            if (entry.Key.StartsWith("trailer.", StringComparison.Ordinal)
                || (entry.Key is "core.commentchar" or "core.commentstring" && entry.Value != "#"))
            {
                support.Require(GitFeature.CommitSetting, $"the setting '{entry.Key}' with {nameof(GitReplayOptions)}.{nameof(GitReplayOptions.RecordsOrigin)}");
            }
        }
    }

    private OperationSupport CheckRevert(string? message)
    {
        const string Key = "revert.reference";
        var support = CheckReplay();
        if (message is null && Configuration?.GetBoolean(Key) == true)
        {
            support.Require(GitFeature.CommitSetting, $"the setting '{Key}'", $"Give the message with {nameof(GitReplayOptions)}.{nameof(GitReplayOptions.Message)}.");
        }

        return support;
    }
}
