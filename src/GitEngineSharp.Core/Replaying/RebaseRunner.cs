using GitEngineSharp.Committing;
using GitEngineSharp.Merging;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Replaying;

/// <summary>Applies the steps of a rebase one after the other, and holds what was created so far.</summary>
internal sealed class RebaseRunner
{
    // The same limit as for the objects of a single merge.
    private const long MaxLength = 2L << 30;

    private readonly GitRepository _repository;
    private readonly GitTreeMergeOptions? _mergeOptions;
    private readonly GitIdentity _committer;
    private readonly CommitMessage _messages;
    private readonly GitRebaseStep[] _steps;
    private readonly List<GitCommit> _commits;
    private readonly List<ObjectId> _emptiedIds;
    private readonly Dictionary<ObjectId, ObjectSource> _objects;
    private long _length;
    private int _next;

    // The current tree, with the objects that the repository lacks.
    private GitTreeSnapshot _tree;
    private CombinedCommit? _current;

    /// <exception cref="ArgumentException">A step is invalid, or an identity cannot be written.</exception>
    /// <exception cref="GitException">There are too many steps, one of them is a merge, or the committer is not known.</exception>
    public RebaseRunner(GitRepository repository, GitRebasePlan plan, GitRebaseOptions options, CancellationToken cancellationToken)
    {
        options.Committer?.ThrowIfNotWritable(nameof(options));
        _repository = repository;
        _mergeOptions = options.Merge;
        _steps = [.. plan.Steps];
        if (_steps.Length > options.MaxCommits)
        {
            throw new GitException($"There are more than {options.MaxCommits} commits to rebase.");
        }

        if (_steps is [{ Action: not GitRebaseAction.Pick }, ..] || Array.Exists(_steps, s => s is null || !Enum.IsDefined(s.Action)))
        {
            throw new ArgumentException("The first step has no previous commit to be combined with, or a step is invalid.", nameof(plan));
        }

        _committer = CommitReplayer.GetCommitter(repository, options.Committer);
        _messages = new CommitMessage(repository.Configuration);
        foreach (var step in _steps)
        {
            GitText.StrictUtf8.GetByteCount(step.Message ?? "");
            ReadCommit(step, cancellationToken);
        }

        var onto = repository.ReadCommit(repository.Objects.Peel(plan.OntoId, cancellationToken), cancellationToken);
        TipId = onto.Id;
        _tree = ReadTree(onto, cancellationToken);
        _commits = [];
        _emptiedIds = [];
        _objects = [];
    }

    /// <summary>Copies a state, so that a result never changes.</summary>
    private RebaseRunner(RebaseRunner other)
    {
        (_repository, _mergeOptions, _committer, _messages, _steps) = (other._repository, other._mergeOptions, other._committer, other._messages, other._steps);
        (_commits, _emptiedIds, _objects) = ([.. other._commits], [.. other._emptiedIds], new(other._objects));
        (_length, _next, _tree, _current, TipId) = (other._length, other._next, other._tree, other._current, other.TipId);
    }

    public ObjectId TipId { get; private set; }

    public IReadOnlyList<GitCommit> Commits => _commits;

    public IReadOnlyList<ObjectId> EmptiedIds => _emptiedIds;

    public IReadOnlyCollection<ObjectSource> Objects => _objects.Values;

    public GitRebase Run(CancellationToken cancellationToken)
    {
        while (_next < _steps.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = _steps[_next];
            var commit = ReadCommit(step, cancellationToken);
            if (step is { Action: GitRebaseAction.Pick, Message: null } && !IsCombinedWithNext && HasTipAsParent(commit))
            {
                TipId = commit.Id;
                _tree = ReadTree(commit, cancellationToken);
                _next++;
                continue;
            }

            var source = new SourceCommit(commit);
            var (label, parentLabel) = CommitReplayer.CreateLabels(source);
            var options = _mergeOptions ?? new GitTreeMergeOptions();
            options = options with
            {
                OursLabel = options.OursLabel ?? "HEAD",
                BaseLabel = options.BaseLabel ?? parentLabel,
                TheirsLabel = options.TheirsLabel ?? label,
            };
            var merge = CommitMerger.Merge(_repository, commit.ParentIds.Count == 0 ? null : commit.ParentIds[0], _tree, commit.Id, options, cancellationToken);
            if (!merge.IsClean)
            {
                return new GitRebase(this, step, merge);
            }

            Apply(step, source, merge.Tree, cancellationToken);
        }

        return new GitRebase(this, null, null);
    }

    /// <summary>Continues with the tree that solves the conflicts of a merge.</summary>
    public GitRebase Continue(GitTreeMerge merge, GitTreeSnapshot tree, CancellationToken cancellationToken)
    {
        // The caller only gives the objects that are not in the merge, which has itself those of the previous steps.
        var created = TreeObjects.FindUsed(tree.Root, [.. tree.Objects, .. merge.Tree.Objects, .. _tree.Objects], cancellationToken);
        var next = new RebaseRunner(this);
        var step = _steps[_next];
        next.Apply(step, new SourceCommit(ReadCommit(step, cancellationToken)), CreateSnapshot(tree.Root, created), cancellationToken, isResolved: true);
        return next.Run(cancellationToken);
    }

    /// <summary>Whether the next step is part of the same commit as the current one.</summary>
    private bool IsCombinedWithNext => _next + 1 < _steps.Length && _steps[_next + 1].Action != GitRebaseAction.Pick;

    private bool HasTipAsParent(GitCommit commit) => commit.ParentIds.Count == 1 && commit.ParentIds[0] == TipId;

    private static GitTreeSnapshot CreateSnapshot(GitTree root, IReadOnlyCollection<ObjectSource> created) => new(root, created, isUnchanged: false);

    private void Apply(GitRebaseStep step, SourceCommit source, GitTreeSnapshot tree, CancellationToken cancellationToken, bool isResolved = false)
    {
        var commit = source.Commit;
        var isEmpty = commit.TreeId == (commit.ParentIds.Count == 0
            ? GitTree.Create([], _repository.HashAlgorithm).Id
            : _repository.ReadCommit(commit.ParentIds[0], cancellationToken).TreeId);
        if (step.Action == GitRebaseAction.Pick)
        {
            var author = source.Author ?? throw new GitException($"The commit {commit.Id} has no author.");
            CommitReplayer.ThrowIfNul(author);

            // Git first keeps the commit as it is if its parent is the right one, and then only changes the message if it is given.
            var message = step.Message is { } given ? CombinedCommit.Prepare(given, _messages)
                : HasTipAsParent(commit) ? source.Message
                : _messages.CleanCopy(source.Message, hasNewLine: false);
            _current = new CombinedCommit
            {
                ParentTreeId = _tree.Id,
                Author = author,
                IsKeptEmpty = isEmpty,
                SourceIds = [commit.Id],
                Messages = [message],
            };
        }
        else
        {
            _current = _current!.Add(source, step, _messages, hasEffect: isEmpty || tree.Id != _tree.Id);
        }

        if (isResolved && step.Message is null && _current.Messages is [var single])
        {
            _current = _current with { Messages = [_messages.CleanEdited(single)] };
        }

        _tree = tree;
        if (!IsCombinedWithNext)
        {
            Finish(_current);
            _current = null;
        }

        _next++;
    }

    private void Finish(CombinedCommit current)
    {
        if (_tree.Id == current.ParentTreeId && !current.IsKeptEmpty)
        {
            _emptiedIds.AddRange(current.SourceIds);
            return;
        }

        var message = current.GetMessage(_messages);
        CommitReplayer.ThrowIfNul(message);
        var commit = new ReplayedCommit(TipId, message, () => current.Author, () => _committer).Create(_tree.Id);
        _commits.Add(commit);
        TipId = commit.Id;
        foreach (var value in _tree.Objects.Append(ObjectSource.FromObject(commit)))
        {
            if (_objects.TryAdd(value.Id, value) && (_length += value.Length) > MaxLength)
            {
                throw new GitException("The rebase creates too many objects to keep them in memory.");
            }
        }
    }

    private GitCommit ReadCommit(GitRebaseStep step, CancellationToken cancellationToken)
    {
        var commit = _repository.ReadCommit(_repository.Objects.Peel(step.CommitId, cancellationToken), cancellationToken);
        return commit.ParentIds.Count > 1 ? throw new GitException($"The commit {commit.Id} is a merge: it cannot be rebased.")
            : _repository.Objects.Shallow.Contains(commit.Id) ? throw new GitTruncatedHistoryException()
            : commit;
    }

    private GitTreeSnapshot ReadTree(GitCommit commit, CancellationToken cancellationToken) =>
        _repository.FindTree(commit.Id, cancellationToken) is { } id
            ? CreateSnapshot(_repository.ReadTree(id, cancellationToken), [])
            : CreateSnapshot(GitTree.Create([], _repository.HashAlgorithm), []);
}
