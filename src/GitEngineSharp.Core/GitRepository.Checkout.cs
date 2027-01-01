using GitEngineSharp.Features;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp;

/// <content>The branches, the tags and the files of the working directory.</content>
public sealed partial class GitRepository
{
    /// <summary>
    /// Whether <see cref="SwitchAsync(string, GitSwitchOptions?, CancellationToken)"/> can work. False if there is no working directory, if a
    /// sparse checkout is active, if Git would run a hook, or in the same cases as <see cref="IsHistorySupported"/>. The files are not
    /// examined: one of them can still need a feature that is not supported.
    /// </summary>
    public bool IsSwitchSupported => IsSupported(CheckSwitch);

    /// <summary>Whether <see cref="ResetAsync"/> can work. See <see cref="IsSwitchSupported"/>.</summary>
    public bool IsResetSupported => IsSupported(() => CheckFiles("reference-transaction"));

    /// <summary>Whether <see cref="RestoreAsync"/> can work. See <see cref="IsSwitchSupported"/>.</summary>
    public bool IsRestoreSupported => IsSupported(() => CheckFiles("post-checkout"));

    /// <summary>
    /// Whether <see cref="CreateBranch"/>, <see cref="DeleteBranch"/>, <see cref="CreateTag"/> and <see cref="DeleteTag"/> can work. False
    /// if Git would run a hook.
    /// </summary>
    public bool IsReferenceChangeSupported => IsSupported(CheckReferences);

    /// <summary>Goes to another branch, like "git switch": changes "HEAD", the index and the files.</summary>
    /// <param name="branch">The short name, such as "main".</param>
    /// <param name="options">How to do it, or null to go to an existing branch and keep the changes.</param>
    /// <param name="cancellationToken">
    /// Cancels the operation. This has no effect once the first file is changed: the working directory would be a mix of two commits.
    /// </param>
    /// <returns>What Git would also report.</returns>
    /// <remarks>
    /// <para>
    /// The changes that are not in a commit are kept if they do not concern the files that differ between the two commits. Otherwise, nothing
    /// is changed. As in Git, ignored files are not protected: they are replaced if the branch has files with the same names. Unlike in Git,
    /// a repository inside the working directory is protected, unless <see cref="GitSwitchOptions.DiscardsChanges"/> is true.
    /// </para>
    /// <para>
    /// The submodules are not changed: only an empty directory is created for a new one, as Git does by default. If a file cannot be
    /// written, because the disk is full for example, some files are already changed, but neither "HEAD" nor the index is.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The name is not valid for a branch, or the options contradict each other.</exception>
    /// <exception cref="GitCheckoutConflictException">Changes or untracked files would be lost. Nothing was changed.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// See <see cref="IsSwitchSupported"/>, or a file needs a filter or an encoding that is not supported, or submodules must be changed
    /// too. Nothing was changed.
    /// </exception>
    /// <exception cref="GitException">
    /// The branch does not exist, or already exists if it must be created; another worktree uses it; a merge or another operation is in
    /// progress; or something in the repository is invalid, such as a name that is not possible on this system. Nothing was changed, unless the
    /// message says that the branch was created but that its settings could not be changed.
    /// </exception>
    /// <exception cref="IOException">A file cannot be read or changed.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or changed.</exception>
    public Task<GitCheckoutResult> SwitchAsync(string branch, GitSwitchOptions? options = null, CancellationToken cancellationToken = default)
    {
        var name = ReferenceNameRules.GetBranchName(branch);
        options ??= new GitSwitchOptions();
        if (options.CreatesBranch)
        {
            ReferenceNameRules.ThrowIfCreationRefused(name, nameof(branch));
        }
        else if (options.StartPoint is not null)
        {
            throw new ArgumentException($"{nameof(GitSwitchOptions.StartPoint)} is only for a branch to create.", nameof(options));
        }

        return ChangeAsync(
            CheckSwitch,
            token => options.CreatesBranch
                ? new HeadMover(this).Create(name, options.StartPoint, options.DiscardsChanges, token)
                : new HeadMover(this).Switch(name, options.DiscardsChanges, token),
            cancellationToken);
    }

    /// <summary>Goes to a commit without any current branch, like "git switch --detach".</summary>
    /// <param name="commitId">The commit, or an annotated tag that designates it.</param>
    /// <param name="discardsChanges">See <see cref="GitSwitchOptions.DiscardsChanges"/>.</param>
    /// <param name="cancellationToken">Cancels the operation, until the first file is changed.</param>
    /// <inheritdoc cref="SwitchAsync(string, GitSwitchOptions?, CancellationToken)"/>
    public Task<GitCheckoutResult> SwitchToCommitAsync(ObjectId commitId, bool discardsChanges = false, CancellationToken cancellationToken = default) =>
        ChangeAsync(CheckSwitch, token => new HeadMover(this).Detach(commitId, discardsChanges, token), cancellationToken);

    /// <summary>
    /// Brings the current branch to a commit, like "git reset", and forgets the merge in progress if there is one. "ORIG_HEAD" then designates
    /// the previous commit.
    /// </summary>
    /// <param name="commitId">The commit, or an annotated tag that designates it.</param>
    /// <param name="mode">What to change besides the branch.</param>
    /// <param name="cancellationToken">Cancels the operation, until the first file is changed.</param>
    /// <returns>What Git would also report.</returns>
    /// <exception cref="GitCheckoutConflictException">With <see cref="GitResetMode.Keep"/>, changes would be lost. Nothing was changed.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// See <see cref="IsResetSupported"/>, or a file needs a filter or an encoding that is not supported. Nothing was changed.
    /// </exception>
    /// <exception cref="GitException">
    /// The commit does not exist, or something in the repository is invalid. <see cref="GitResetMode.Soft"/> and
    /// <see cref="GitResetMode.Keep"/> are refused during a merge. Nothing was changed.
    /// </exception>
    /// <exception cref="IOException">A file cannot be read or changed.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or changed.</exception>
    public Task<GitCheckoutResult> ResetAsync(ObjectId commitId, GitResetMode mode = GitResetMode.Mixed, CancellationToken cancellationToken = default) =>
        Enum.IsDefined(mode)
            ? ChangeAsync(() => CheckFiles("reference-transaction"), token => new HeadMover(this).Reset(commitId, mode, token), cancellationToken)
            : throw new ArgumentOutOfRangeException(nameof(mode));

    /// <summary>
    /// Brings files back to their state in the index or in a commit, like "git restore". <b>Their changes are lost</b>, and so are the untracked
    /// files that are at their place. The files that the source does not have, but that are tracked, are deleted.
    /// </summary>
    /// <param name="paths">
    /// The files and the directories, from the root of the repository. "." designates everything. These are not patterns: "*" is an ordinary
    /// character.
    /// </param>
    /// <param name="options">What to restore, or null to restore the files from the index.</param>
    /// <param name="cancellationToken">Cancels the operation, until the first file is changed.</param>
    /// <returns>What Git would also report.</returns>
    /// <exception cref="ArgumentException">A path is invalid, there is none, or there is nothing to restore.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// See <see cref="IsRestoreSupported"/>, or a file needs a filter or an encoding that is not supported. Nothing was changed.
    /// </exception>
    /// <exception cref="GitException">
    /// A path designates nothing, the index has several contents for a file because of a conflict, or something in the repository is invalid.
    /// Nothing was changed.
    /// </exception>
    /// <exception cref="IOException">A file cannot be read or changed.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or changed.</exception>
    public Task<GitCheckoutResult> RestoreAsync(
        IEnumerable<GitPath> paths, GitRestoreOptions? options = null, CancellationToken cancellationToken = default)
    {
        var selection = new RestoreSelection(paths);
        options ??= new GitRestoreOptions();
        return options.RestoresFiles || options.RestoresIndex
            ? ChangeAsync(() => CheckFiles("post-checkout"), token => Restore(selection, options, token), cancellationToken)
            : throw new ArgumentException("There is nothing to restore.", nameof(options));
    }

    /// <summary>Creates a branch, like "git branch". The current branch stays the same.</summary>
    /// <param name="name">The short name, such as "main".</param>
    /// <param name="startPoint">The first commit, or null for the current one.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="ArgumentException">The name is not valid for a branch.</exception>
    /// <exception cref="GitFeatureNotSupportedException">See <see cref="IsReferenceChangeSupported"/>.</exception>
    /// <exception cref="GitException">
    /// The branch already exists or its name conflicts with another one, or the commit does not exist. Nothing was changed, unless the message
    /// says that the branch was created but that its settings could not be changed.
    /// </exception>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    public void CreateBranch(string name, ObjectId? startPoint = null, CancellationToken cancellationToken = default)
    {
        var fullName = ReferenceNameRules.GetBranchName(name);
        ReferenceNameRules.ThrowIfCreationRefused(fullName, nameof(name));
        ChangeReferences(() => LocalReferences.CreateBranch(this, fullName, startPoint, cancellationToken), cancellationToken);
    }

    /// <summary>Deletes a branch with its log and its settings, like "git branch --delete".</summary>
    /// <param name="name">The short name.</param>
    /// <param name="isForced">
    /// Whether to delete it even if its upstream branch, or the current commit if there is none, does not contain all its commits.
    /// <b>These commits can then be lost.</b>
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="ArgumentException">The name is not valid for a branch.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// See <see cref="IsReferenceChangeSupported"/>, or <see cref="IsHistorySupported"/> if the deletion is not forced.
    /// </exception>
    /// <exception cref="GitException">
    /// The branch does not exist, is not merged, or is that of a worktree. Nothing was changed, unless the message says that the branch was
    /// deleted but that its settings could not be.
    /// </exception>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    public void DeleteBranch(string name, bool isForced = false, CancellationToken cancellationToken = default)
    {
        var fullName = ReferenceNameRules.GetBranchName(name);
        ChangeReferences(() => LocalReferences.DeleteBranch(this, fullName, isForced, cancellationToken), cancellationToken);
    }

    /// <summary>Creates a tag that designates an object of the repository, like "git tag" without a message.</summary>
    /// <param name="name">The short name, such as "v1.0.0".</param>
    /// <param name="targetId">The commit, or a <see cref="GitTag"/> to give it a name.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="ArgumentException">The name is not valid for a tag.</exception>
    /// <exception cref="GitFeatureNotSupportedException">See <see cref="IsReferenceChangeSupported"/>.</exception>
    /// <exception cref="GitException">
    /// The tag already exists or its name conflicts with another one, or the object does not exist. Nothing was changed.
    /// </exception>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    public void CreateTag(string name, ObjectId targetId, CancellationToken cancellationToken = default)
    {
        var fullName = ReferenceNameRules.GetTagName(name);
        ReferenceNameRules.ThrowIfCreationRefused(fullName, nameof(name));
        ChangeReferences(() => LocalReferences.CreateTag(this, fullName, targetId, cancellationToken), cancellationToken);
    }

    /// <summary>Deletes a tag, like "git tag --delete". That of the server stays.</summary>
    /// <param name="name">The short name.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="ArgumentException">The name is not valid for a tag.</exception>
    /// <exception cref="GitFeatureNotSupportedException">See <see cref="IsReferenceChangeSupported"/>.</exception>
    /// <exception cref="GitException">The tag does not exist. Nothing was changed.</exception>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    public void DeleteTag(string name, CancellationToken cancellationToken = default)
    {
        var fullName = ReferenceNameRules.GetTagName(name);
        ChangeReferences(() => LocalReferences.DeleteTag(this, fullName, cancellationToken), cancellationToken);
    }

    /// <summary>Checks what a clone and a change of branch need.</summary>
    internal OperationSupport CheckSwitch() => CheckFiles("reference-transaction", "post-checkout");

    /// <summary>Writes the files of "HEAD" in the empty working directory of a new repository.</summary>
    /// <param name="warn">Receives what Git would also report without failing.</param>
    /// <param name="cancellationToken">Cancels the operation at any time.</param>
    /// <remarks>If this fails, the files that were written are deleted.</remarks>
    /// <exception cref="GitException">Something in the commit is invalid, not supported, or impossible on this system.</exception>
    /// <exception cref="IOException">A file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be written.</exception>
    internal void WriteFirstFiles(Action<string>? warn, CancellationToken cancellationToken)
    {
        if (Head.TargetId is not { } id)
        {
            return;
        }

        var treeId = (FindCommit(id, cancellationToken) ?? throw new GitException($"The object {id} is not a commit.")).TreeId;
        var writer = new WorkingTreeWriter(WorkingDirectory!);
        using var index = IndexFile.Create(Disk!).Lock(cancellationToken);
        var plan = new TreeCheckout(this, index.Index).PlanUpdate(null, treeId, keepsStaged: true, cancellationToken);
        try
        {
            writer.Apply(plan, cancellationToken);
            foreach (var warning in warn is null ? [] : writer.Warnings)
            {
                warn!(warning);
            }

            index.Index = plan.Index;
            index.Commit(cancellationToken);
        }
        catch
        {
            writer.Undo();
            throw;
        }
    }

    private static bool IsSupported(Func<OperationSupport> check)
    {
        try
        {
            return check().IsSupported;
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            // The methods will give the same error.
            return false;
        }
    }

    private GitCheckoutResult Restore(RestoreSelection selection, GitRestoreOptions options, CancellationToken cancellationToken)
    {
        ObjectId? sourceTreeId = null;
        if (options.SourceId is not null || options.RestoresIndex)
        {
            var source = options.SourceId ?? Head.TargetId ?? throw new GitException("The current branch has no commit yet: the index cannot be restored from it.");
            var target = Objects.Peel(source, cancellationToken);
            sourceTreeId = Objects.FindType(target) == GitObjectType.Commit ? ReadCommit(target, cancellationToken).TreeId : target;
        }

        var writer = new WorkingTreeWriter(WorkingDirectory!);
        using var index = IndexFile.Create(Disk!).Lock(cancellationToken);
        var plan = new TreeCheckout(this, index.Index).PlanRestore(
            selection, sourceTreeId, options.RestoresIndex, options.RestoresFiles, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        writer.Apply(plan, CancellationToken.None);
        index.Commit(CancellationToken.None);
        return new GitCheckoutResult(writer.Warnings);
    }

    private OperationSupport CheckReferences()
    {
        var support = new OperationSupport(Options);
        LocalReferences.Check(Disk, support);
        return support;
    }

    /// <summary>Checks what changing the index or the files needs.</summary>
    /// <param name="hooks">What Git would run, besides the hook of the index.</param>
    private OperationSupport CheckFiles(params ReadOnlySpan<string> hooks)
    {
        if (Disk is not { WorkTree: not null } disk)
        {
            throw new GitException("The repository has no working directory: it is bare or in memory.");
        }

        var support = CheckHistory();
        HeadMover.Check(disk, support);
        foreach (var hook in hooks)
        {
            HookFinder.Check(disk, hook, support);
        }

        return support;
    }

    /// <summary>Makes a change of the working directory, which can be long, on another thread.</summary>
    private async Task<T> ChangeAsync<T>(Func<OperationSupport> check, Func<CancellationToken, T> change, CancellationToken cancellationToken)
    {
        check().ThrowIfUnsupported();
        await ChangeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => change(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ChangeLock.Release();
        }
    }

    private void ChangeReferences(Action change, CancellationToken cancellationToken)
    {
        CheckReferences().ThrowIfUnsupported();
        ChangeLock.Wait(cancellationToken);
        try
        {
            change();
        }
        finally
        {
            ChangeLock.Release();
        }
    }
}
