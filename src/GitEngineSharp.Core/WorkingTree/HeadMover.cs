using GitEngineSharp.Features;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>Changes "HEAD" together with the index and the files. The references stay locked until everything else is done.</summary>
/// <param name="repository">The repository, which must have a working tree.</param>
internal sealed class HeadMover(GitRepository repository)
{
    private const string Head = "HEAD";

    private readonly DiskRepository _disk = repository.Disk!;
    private readonly DiskReferenceStore _references = (DiskReferenceStore)repository.References;
    private readonly OperationState _state = new(repository.Disk!.Location);

    /// <summary>Goes to an existing branch.</summary>
    public GitCheckoutResult Switch(GitPath branch, bool discardsChanges, CancellationToken cancellationToken)
    {
        var tipId = _references.Find(branch)?.TargetId ?? throw new GitException($"The branch '{LocalReferences.GetShortName(branch)}' does not exist.");
        ThrowIfUsedElsewhere(branch);
        var update = new ReferenceUpdate(Head, ReferenceValue.To(branch));
        return Move(update, LocalReferences.GetShortName(branch), ResolveCommit(tipId, cancellationToken), discardsChanges, [], cancellationToken);
    }

    /// <summary>Goes to a commit, without any current branch.</summary>
    public GitCheckoutResult Detach(ObjectId id, bool discardsChanges, CancellationToken cancellationToken)
    {
        var commitId = ResolveCommit(id, cancellationToken);
        var update = new ReferenceUpdate(Head, ReferenceValue.To(commitId)) { FollowsSymbolic = false };
        return Move(update, commitId.ToString(), commitId, discardsChanges, [], cancellationToken);
    }

    /// <summary>Creates a branch and goes to it.</summary>
    public GitCheckoutResult Create(GitPath branch, ObjectId? startPoint, bool discardsChanges, CancellationToken cancellationToken)
    {
        ThrowIfUsedElsewhere(branch);
        if (_references.Read(branch) is not null)
        {
            throw new GitException($"The branch '{LocalReferences.GetShortName(branch)}' already exists.");
        }

        var head = ReadHead();
        var commitId = startPoint is { } id ? ResolveCommit(id, cancellationToken) : head.TargetId;
        var creation = commitId is { } tipId
            ? LocalReferences.CreateBranchUpdate(repository, branch, tipId, startPoint is null ? Head : tipId.ToString())
            : null;
        var tracking = startPoint is null && commitId is not null ? BranchTracking.Find(_disk.Configuration, branch, head) : null;
        var update = new ReferenceUpdate(Head, ReferenceValue.To(branch));

        // Like Git, looks at neither the index nor the files if the commit stays the same.
        var result = Move(
            update, LocalReferences.GetShortName(branch), startPoint is null && !discardsChanges ? null : commitId, discardsChanges, creation is null ? [] : [creation], cancellationToken);
        LocalReferences.Configure(branch, "created", () => tracking?.Write(_disk.Configuration));
        return result;
    }

    /// <summary>Brings the current branch to a commit.</summary>
    public GitCheckoutResult Reset(ObjectId id, GitResetMode mode, CancellationToken cancellationToken)
    {
        var commitId = ResolveCommit(id, cancellationToken);
        if (mode is GitResetMode.Soft or GitResetMode.Keep)
        {
            _state.ThrowIfMerging();
        }

        _state.ThrowIfStashed();
        var head = ReadHead();
        var treeId = repository.ReadCommit(commitId, cancellationToken).TreeId;
        var writer = new WorkingTreeWriter(_disk.WorkTree!);
        using var index = IndexFile.Create(_disk).Lock(cancellationToken);
        CheckoutPlan? plan = null;
        switch (mode)
        {
            case GitResetMode.Soft:
                TreeCheckout.ThrowIfConflicted(index.Index);
                break;
            case GitResetMode.Mixed:
                index.Index = new TreeCheckout(repository, index.Index).ResetIndex(treeId, cancellationToken);
                break;
            case GitResetMode.Hard:
                plan = new TreeCheckout(repository, index.Index).PlanReset(treeId, cancellationToken);
                break;
            case GitResetMode.Keep:
                plan = new TreeCheckout(repository, index.Index).PlanUpdate(GetTree(head.TargetId, cancellationToken), treeId, keepsStaged: false, cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var original = ReferenceValue.To(head.TargetId ?? ObjectId.Null(commitId.Algorithm));
        _references.Update(
            [
                new ReferenceUpdate(Head, ReferenceValue.To(commitId)) { Expected = original, Message = $"reset: moving to {commitId}" },
                .. GetOriginalHead(head.TargetId),
            ],
            () => Apply(plan, writer, index),
            cancellationToken);
        _state.RemoveMerge();
        return new GitCheckoutResult(writer.Warnings);
    }

    /// <summary>Remembers the previous commit, like Git.</summary>
    private IEnumerable<ReferenceUpdate> GetOriginalHead(ObjectId? id)
    {
        const string Name = "ORIG_HEAD";
        ReferenceValue? value = id is { } previous ? ReferenceValue.To(previous) : null;
        return value is not null || _references.Read(Name) is not null ? [new ReferenceUpdate(Name, value) { FollowsSymbolic = false }] : [];
    }

    /// <summary>Changes "HEAD" and the files.</summary>
    /// <param name="update">The new value of "HEAD".</param>
    /// <param name="destination">Its name in the log.</param>
    /// <param name="commitId">The commit whose files to write, or null to leave the index and the files as they are.</param>
    /// <param name="discardsChanges">Whether to lose the changes of the user.</param>
    /// <param name="others">The other references to change.</param>
    /// <param name="cancellationToken">Cancels the operation, until the first change.</param>
    private GitCheckoutResult Move(
        ReferenceUpdate update, string destination, ObjectId? commitId, bool discardsChanges, ReferenceUpdate[] others, CancellationToken cancellationToken)
    {
        _state.ThrowIfInProgress();
        var head = ReadHead();
        var origin = head.SymbolicTarget is { } current ? LocalReferences.GetShortName(current) : head.TargetId?.ToString();
        update = update with
        {
            Expected = head.SymbolicTarget is { } target ? ReferenceValue.To(target) : ReferenceValue.To(head.TargetId!.Value),
            Message = $"checkout: moving from {origin} to {destination}",
        };
        var writer = new WorkingTreeWriter(_disk.WorkTree!);
        using var index = commitId is null ? null : IndexFile.Create(_disk).Lock(cancellationToken);
        CheckoutPlan? plan = null;
        if (index is not null)
        {
            var checkout = new TreeCheckout(repository, index.Index);
            var treeId = repository.ReadCommit(commitId!.Value, cancellationToken).TreeId;
            plan = discardsChanges
                ? checkout.PlanReset(treeId, cancellationToken)
                : checkout.PlanUpdate(GetTree(head.TargetId, cancellationToken), treeId, keepsStaged: true, cancellationToken);
        }

        _references.Update(
            [.. others, update],
            () =>
            {
                // The files were compared with this commit.
                if (ReadHead().TargetId != head.TargetId)
                {
                    throw new GitException("Another program has just changed the current branch. Nothing was changed.");
                }

                Apply(plan, writer, index);
            },
            cancellationToken);
        _state.RemoveMessages();
        return new GitCheckoutResult(writer.Warnings);
    }

    /// <summary>Changes the files, then the index. This cannot be canceled: the user would have a mix of two commits.</summary>
    private static void Apply(CheckoutPlan? plan, WorkingTreeWriter writer, LockedIndex? index)
    {
        if (plan is not null)
        {
            writer.Apply(plan, CancellationToken.None);
            index!.Index = plan.Index;
        }

        index?.Commit(CancellationToken.None);
    }

    private GitReference ReadHead() => _references.Find(Head) ?? throw new GitException("The repository has no HEAD.");

    private ObjectId? GetTree(ObjectId? commitId, CancellationToken cancellationToken) =>
        commitId is { } id ? repository.ReadCommit(id, cancellationToken).TreeId : null;

    private ObjectId ResolveCommit(ObjectId id, CancellationToken cancellationToken) =>
        repository.FindCommit(id, cancellationToken)?.Id ?? throw new GitException($"The object {id} is not a commit.");

    /// <summary>Refuses a branch that another worktree uses: committing in one would change the other.</summary>
    private void ThrowIfUsedElsewhere(GitPath branch)
    {
        if (ReadHead().SymbolicTarget != branch
            && CheckedOutBranches.Find(_disk, _references).TryGetValue(branch, out var directory)
            && directory != _disk.Location.GitDirectory)
        {
            throw new GitException($"The branch '{LocalReferences.GetShortName(branch)}' is already used by the worktree of '{directory}'.");
        }
    }

    /// <summary>Records what prevents any change of the index and of the files.</summary>
    /// <param name="disk">The repository.</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void Check(DiskRepository disk, OperationSupport support)
    {
        const string SparseKey = "core.sparseCheckout";
        if (disk.Configuration.GetBoolean(SparseKey) == true)
        {
            support.Require(GitFeature.SparseCheckout, $"the configuration '{SparseKey}'", "'git sparse-checkout disable' brings all the files back.");
        }

        if (IndexSettings.Read(disk.Configuration).UnsupportedFeature is var (feature, key))
        {
            support.Require(feature, $"the setting '{key}'");
        }

        HookFinder.Check(disk, "post-index-change", support);
    }
}
