using GitEngineSharp.Attributes;
using GitEngineSharp.Configuration;
using GitEngineSharp.Features;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Computes how to bring the index and the working tree to another tree. Everything is examined before the first change. For a single use:
/// neither the index nor the files can change before the end of <see cref="WorkingTreeWriter.Apply"/>.
/// </summary>
internal sealed class TreeCheckout
{
    private readonly GitRepository _repository;
    private readonly DiskRepository _disk;
    private readonly StagingIndex _index;
    private readonly WorkingTreeFiles _files;
    private readonly WorkingTreeComparer _comparer;
    private readonly FileComparer _properties;
    private readonly FileNameFolding _folding;

    /// <param name="repository">The repository, which must have a working tree.</param>
    /// <param name="index">The current index, which must be locked.</param>
    /// <exception cref="GitException">A setting is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">Some files are deliberately missing from the working tree.</exception>
    public TreeCheckout(GitRepository repository, StagingIndex index)
    {
        _repository = repository;
        _disk = repository.Disk!;
        _index = index;
        StatusReader.CheckSparse(_disk, index);
        _files = new WorkingTreeFiles(_disk.WorkTree!);
        _comparer = new WorkingTreeComparer(_disk, repository.Objects, index, () => null);
        _properties = new FileComparer(_disk.Configuration);
        _folding = FileNameFolding.Detect(_disk);
    }

    /// <summary>
    /// Goes from a tree to another one and keeps the changes of the user, like "git switch" and "git read-tree -m -u". A path that both trees
    /// have in the same state is left as it is in the index and in the working tree.
    /// </summary>
    /// <param name="oldTreeId">The tree on which the changes of the user are based, or null if there is none.</param>
    /// <param name="newTreeId">The new one.</param>
    /// <param name="keepsStaged">Whether the new index has the staged changes too, or only what the new tree has.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitCheckoutConflictException">Changes or untracked files would be lost.</exception>
    /// <exception cref="GitFeatureNotSupportedException">A file needs something that is not supported.</exception>
    /// <exception cref="GitException">The index contains a conflict, or something in the new tree is invalid or impossible.</exception>
    /// <exception cref="IOException">A file cannot be read, or its name is not valid Unicode.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read.</exception>
    public CheckoutPlan PlanUpdate(ObjectId? oldTreeId, ObjectId newTreeId, bool keepsStaged, CancellationToken cancellationToken)
    {
        ThrowIfConflicted(_index);
        var current = _index.Entries;
        var old = oldTreeId is { } oldId ? ReadIndex(oldId, cancellationToken) : new StagingIndex(_index.Algorithm);
        var result = ReadIndex(newTreeId, cancellationToken);
        var target = result.Entries.ToArray();
        var tracked = new HashSet<GitPath>();
        foreach (var entry in current)
        {
            tracked.Add(_folding.Fold(entry.Path));
        }

        var obstacles = new UntrackedObstacles(_disk, _files, p => tracked.Contains(_folding.Fold(p)));
        var plan = new CheckoutPlan(result) { Replaceable = obstacles.Replaceable };
        plan.Contents = CreateContents(result, plan.Removed);
        var modified = new SortedSet<GitPath>();
        var kept = new List<IndexEntry>();
        var absent = new List<GitPath>();

        // Without an index, nothing was ever checked out: the files that are missing were not deleted by the user.
        var isNew = _index.Version is null;
        var (i, o, t) = (0, 0, 0);
        while (i < current.Length || o < old.Entries.Length || t < target.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Min(Min(GetPath(current, i), GetPath(old.Entries, o)), GetPath(target, t))!.Value;
            var mine = GetPath(current, i) == path ? current[i++] : null;
            var before = GetPath(old.Entries, o) == path ? old.Entries[o++] : null;
            var after = GetPath(target, t) == path ? target[t++] : null;
            if (mine is not null && AreSame(mine, after))
            {
                // Nothing to do, whatever the state of the file is.
            }
            else if (AreSame(before, after) && !(mine is null && isNew))
            {
                // Only the user has changed the path.
                if (mine is null)
                {
                    absent.Add(path);
                }
                else
                {
                    kept.Add(mine);
                }
            }
            else if (mine is null && before is not null && after is not null && !isNew)
            {
                modified.Add(path);
            }
            else if (mine is null)
            {
                // If the user has only removed the path from the index, the file remains, and would seem to be a new one.
                obstacles.Check(path, after?.Mode == GitFileMode.Submodule, cancellationToken);
                if (after is not null)
                {
                    plan.Written.Add(after);
                }
            }
            else if (!AreSame(mine, before) || !IsUnchanged(mine, cancellationToken))
            {
                modified.Add(path);
            }
            else if (after is null)
            {
                plan.Removed.Add(mine);
            }
            else
            {
                if (mine.Mode == GitFileMode.Submodule && _files.Read(path) is { Mode: not GitFileMode.Directory })
                {
                    // Git replaces the directory without looking at what the user did with it.
                    modified.Add(path);
                }

                obstacles.Check(path, after.Mode == GitFileMode.Submodule, cancellationToken);
                plan.Written.Add(after);
            }
        }

        absent.ForEach(p => result.Remove(p));

        foreach (var entry in kept)
        {
            if (HasIncompatible(result, entry.Path))
            {
                modified.Add(entry.Path);
            }
            else
            {
                result.Add(entry);
            }
        }

        if (modified.Count > 0 || obstacles.Blocking.Count > 0)
        {
            throw new GitCheckoutConflictException([.. modified], [.. obstacles.Blocking]);
        }

        CheckChanges(plan, cancellationToken);
        return keepsStaged ? plan : plan with { Index = ReadIndex(newTreeId, cancellationToken) };
    }

    /// <summary>
    /// Brings the index and the tracked files to a tree and loses all the changes, like "git reset --hard". The untracked files that are at
    /// the place of files to write are lost too.
    /// </summary>
    /// <param name="newTreeId">The tree.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <inheritdoc cref="PlanUpdate"/>
    public CheckoutPlan PlanReset(ObjectId newTreeId, CancellationToken cancellationToken)
    {
        var result = ReadIndex(newTreeId, cancellationToken);
        var plan = new CheckoutPlan(result);
        plan.Contents = CreateContents(result, plan.Removed);
        AddDifferences(plan, _index.Entries.ToArray(), result.Entries.ToArray(), result, cancellationToken);
        CheckChanges(plan, cancellationToken);
        return plan;
    }

    /// <summary>Gives the index of a tree and leaves the files as they are, like "git reset --mixed".</summary>
    /// <inheritdoc cref="PlanUpdate"/>
    public StagingIndex ResetIndex(ObjectId newTreeId, CancellationToken cancellationToken)
    {
        var result = ReadIndex(newTreeId, cancellationToken);

        // The user can still ask for the conflicts again.
        result.ResolveUndo = _index.ResolveUndo;
        foreach (var entry in _index.Entries)
        {
            if (entry.Stage != 0)
            {
                result.ResolveUndo ??= new ResolveUndo();
                result.ResolveUndo.Record(entry);
            }
            else if (!AreSame(entry, result.Find(entry.Path)))
            {
                ThrowIfSkipped(entry);
            }
        }

        return result;
    }

    /// <summary>Makes files the same as in a tree or as in the index, and loses their changes, like "git restore".</summary>
    /// <param name="selection">The files.</param>
    /// <param name="sourceTreeId">The tree, or null to use the index.</param>
    /// <param name="changesIndex">Whether to change the index.</param>
    /// <param name="changesFiles">Whether to change the working tree.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The plan, whose index is the current one, already changed.</returns>
    /// <inheritdoc cref="PlanUpdate"/>
    public CheckoutPlan PlanRestore(
        RestoreSelection selection, ObjectId? sourceTreeId, bool changesIndex, bool changesFiles, CancellationToken cancellationToken)
    {
        var source = sourceTreeId is { } id ? ReadIndex(id, cancellationToken) : _index;
        var restored = Select(source, selection);
        var known = Select(_index, selection);
        selection.ThrowIfUnused();
        if (sourceTreeId is null && restored.Find(e => e.Stage != 0) is { } conflict)
        {
            throw new GitException($"'{Show(conflict.Path)}' is in conflict: the index does not have a single content for it.");
        }

        if (sourceTreeId is null && restored.Find(e => e.IsIntentToAdd) is { } empty)
        {
            throw new GitException($"The index has no content for '{Show(empty.Path)}': only its path was added.");
        }

        // As in Git, the attributes are those of the files, then those of the index. A restored ".gitattributes" matters at once.
        var attributes = new ContentComparer(_disk, _repository.Objects, _index, _files);
        var plan = new CheckoutPlan(_index);
        var changed = new Lazy<Dictionary<GitPath, IndexEntry?>>(() =>
        {
            var result = plan.Removed.ToDictionary(e => e.Path, _ => default(IndexEntry));
            plan.Written.ForEach(e => result[e.Path] = e);
            return result;
        });
        plan.Contents = new CheckoutContents(_repository, ReadAttributes);
        if (changesFiles)
        {
            AddDifferences(plan, known, restored, source, cancellationToken);
            CheckChanges(plan, cancellationToken);
        }

        if (changesIndex)
        {
            foreach (var entry in known.Where(e => source.Find(e.Path) is null))
            {
                _index.Remove(entry.Path);
            }

            foreach (var entry in restored.Where(e => _index.Find(e.Path) is not { IsIntentToAdd: false } same || !AreSame(same, e)))
            {
                _index.Add(entry);
            }
        }

        return plan;

        AttributeContent? ReadAttributes(GitPath path) =>
            !changed.Value.TryGetValue(path, out var entry) ? attributes.ReadAttributes(path)
            : entry is null ? null
            : ReadBlobAttributes(entry);
    }

    /// <summary>Reads the index that a tree gives, with what is known about the files that do not change.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="treeId">The tree.</param>
    /// <param name="current">The current index.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitException">The tree is missing, corrupted, too large or contains names that are not allowed.</exception>
    public static StagingIndex ReadIndex(GitRepository repository, ObjectId treeId, StagingIndex current, CancellationToken cancellationToken)
    {
        return IndexTreeReader.Read(ReadTree(treeId, cancellationToken), ReadTree, cancellationToken, current);

        // Git knows the empty tree even if it is not in the repository.
        GitTree ReadTree(ObjectId id, CancellationToken token) =>
            GitTree.Create([], id.Algorithm) is var empty && id == empty.Id ? empty : repository.ReadTree(id, token);
    }

    /// <summary>Refuses an index that contains a conflict.</summary>
    /// <exception cref="GitException">There is a conflict.</exception>
    public static void ThrowIfConflicted(StagingIndex index)
    {
        foreach (var entry in index.Entries)
        {
            if (entry.Stage != 0)
            {
                throw new GitException($"'{Show(entry.Path)}' is in conflict. Resolve the conflicts first.");
            }
        }
    }

    private static string Show(GitPath path) => UntrustedText.Neutralize(path.ToString());

    private static GitPath? GetPath(ReadOnlySpan<IndexEntry> entries, int position) =>
        position < entries.Length ? entries[position].Path : default(GitPath?);

    private static GitPath? Min(GitPath? left, GitPath? right) => left is null || right < left ? right ?? left : left;

    private static bool AreSame(IndexEntry? left, IndexEntry? right) => left?.Mode == right?.Mode && left?.Id == right?.Id;

    private static List<IndexEntry> Select(StagingIndex index, RestoreSelection selection)
    {
        var result = new List<IndexEntry>();
        foreach (var entry in index.Entries)
        {
            if (selection.Contains(entry))
            {
                result.Add(entry);
            }
        }

        return result;
    }

    /// <summary>Whether an index contains a file at the place of a directory of a path, or files inside this path.</summary>
    private static bool HasIncompatible(StagingIndex index, GitPath path)
    {
        for (var directory = path.GetDirectory(); !directory.IsEmpty; directory = directory.GetDirectory())
        {
            if (index.Find(directory) is not null)
            {
                return true;
            }
        }

        return !index.GetEntries(path).IsEmpty;
    }

    /// <summary>Refuses to touch a file that the user has excluded from the working tree.</summary>
    private static void ThrowIfSkipped(IndexEntry entry)
    {
        if (entry.IsSkippedInWorkTree)
        {
            throw new GitFeatureNotSupportedException(
                GitFeature.SparseCheckout,
                $"the file '{entry.Path}', which must not be in the working tree",
                "'git update-index --no-skip-worktree' brings it back.");
        }
    }

    private StagingIndex ReadIndex(ObjectId treeId, CancellationToken cancellationToken) =>
        ReadIndex(_repository, treeId, _index, cancellationToken);

    /// <summary>Whether a tracked file is the one of its entry, or is missing: deleting or replacing it then loses nothing.</summary>
    private bool IsUnchanged(IndexEntry entry, CancellationToken cancellationToken)
    {
        ThrowIfSkipped(entry);
        if (entry.Mode == GitFileMode.Submodule)
        {
            // As in Git, the state of a submodule prevents nothing: its directory stays if it is not empty.
            return true;
        }

        if (_files.Read(entry.Path) is not { } file)
        {
            return !HasReplacedParent(entry.Path);
        }

        // Even if the user has promised not to change the file, as in Git.
        return file.Mode != GitFileMode.Directory
            && _comparer.Compare(entry with { IsAssumedValid = false }, cancellationToken).Status == GitFileStatus.Unchanged;
    }

    /// <summary>Whether the user has replaced a directory of a path by a file or a link.</summary>
    private bool HasReplacedParent(GitPath path)
    {
        for (var directory = path.GetDirectory(); !directory.IsEmpty; directory = directory.GetDirectory())
        {
            if (_files.Read(directory) is { } state)
            {
                return state.Mode != GitFileMode.Directory;
            }
        }

        return false;
    }

    /// <summary>Whether a file must be written to be exactly what a checkout gives.</summary>
    private bool NeedsWrite(IndexEntry entry, CancellationToken cancellationToken)
    {
        if (AreSame(_index.Find(entry.Path), entry) && entry.IsSkippedInWorkTree)
        {
            return false;
        }

        var file = _files.Read(entry.Path);
        if (entry.Mode == GitFileMode.Submodule || file is not { Mode: not GitFileMode.Directory } state)
        {
            return entry.Mode != GitFileMode.Submodule || file?.Mode != GitFileMode.Directory;
        }

        // Like Git, writes the file again if its date has changed: only the content that a checkout gives is wanted, and not another one that
        // Git would store in the same way.
        entry = entry with { IsAssumedValid = false };
        var comparison = _properties.Compare(_index, entry, state);
        var isRacy = comparison == FileComparison.Unknown
            && entry.Stamp.Size == state.Stamp.Size
            && entry.Stamp.ModificationSeconds == state.Stamp.ModificationSeconds;
        return comparison != FileComparison.Same
            && !(isRacy && _comparer.Compare(entry, cancellationToken).Status == GitFileStatus.Unchanged);
    }

    /// <summary>Adds the files that are not in the source any more, then those to write.</summary>
    private void AddDifferences(
        CheckoutPlan plan, IEnumerable<IndexEntry> current, IEnumerable<IndexEntry> restored, StagingIndex source, CancellationToken cancellationToken)
    {
        // On some file systems, a removed path can also be that of a file to write.
        var removed = new HashSet<GitPath>();
        foreach (var entry in current)
        {
            if (source.Find(entry.Path) is null && removed.Add(_folding.Fold(entry.Path)))
            {
                ThrowIfSkipped(entry);
                plan.Removed.Add(entry);
            }
        }

        foreach (var entry in restored)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NeedsWrite(entry, cancellationToken) || (removed.Count > 0 && removed.Contains(_folding.Fold(entry.Path))))
            {
                if (_index.Find(entry.Path) is { } known)
                {
                    ThrowIfSkipped(known);
                }

                plan.Written.Add(entry);
            }
        }
    }

    /// <summary>
    /// Gives the attributes that the files will have: those of the new index then, for what it does not have, those of the working tree.
    /// </summary>
    private CheckoutContents CreateContents(StagingIndex index, List<IndexEntry> removed)
    {
        var removedPaths = new Lazy<HashSet<GitPath>>(() => [.. removed.Select(e => e.Path)]);
        return new CheckoutContents(_repository, Read);

        AttributeContent? Read(GitPath path) =>
            index.Find(path) is { Mode: GitFileMode.File or GitFileMode.Executable, IsIntentToAdd: false } entry ? ReadBlobAttributes(entry)
                : _files.Read(path) is not null && !removedPaths.Value.Contains(path) ? AttributeSources.ReadFile(_files.GetFullPath(path), followsLinks: false)
                : null;
    }

    private AttributeContent? ReadBlobAttributes(IndexEntry entry) =>
        entry.Mode is GitFileMode.File or GitFileMode.Executable
        && _repository.Objects.Read(entry.Id, CancellationToken.None) is { Type: GitObjectType.Blob } blob
            ? new AttributeContent(blob.Content, IsObject: true)
            : null;

    /// <summary>Checks all that can prevent the changes, so that they are not interrupted in the middle.</summary>
    private void CheckChanges(CheckoutPlan plan, CancellationToken cancellationToken)
    {
        var support = new OperationSupport(_repository.Options);
        const string RecurseKey = "submodule.recurse";
        if (_disk.Configuration.GetBoolean(RecurseKey) == true)
        {
            foreach (var entry in plan.Index.Entries)
            {
                if (entry.Mode == GitFileMode.Submodule)
                {
                    support.Require(GitFeature.Submodule, $"the configuration '{RecurseKey}' and the submodule '{entry.Path}'");
                    break;
                }
            }
        }

        foreach (var entry in plan.Written)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FileNames.ToFileSystem(entry.Path) is null)
            {
                throw new GitException($"Windows does not allow a file with the name '{Show(entry.Path)}'.");
            }

            if (!FileNames.HasPossibleLength(_disk.WorkTree!, entry.Path))
            {
                throw new GitException($"The path '{Show(entry.Path)}' is too long for this system.");
            }

            plan.Contents!.Check(entry, support, cancellationToken);
        }

        support.ThrowIfUnsupported();
        foreach (var entry in plan.Removed)
        {
            FileNames.ToFileSystem(entry.Path);
        }

        if (_folding.IsNeeded && plan.Written.Count > 0)
        {
            CheckNames(plan);
        }
    }

    /// <summary>
    /// Refuses to write files that would be the same one on this file system, although Git distinguishes their names. Those that are already
    /// there prevent nothing.
    /// </summary>
    private void CheckNames(CheckoutPlan plan)
    {
        var written = plan.Written.Select(e => e.Path).ToHashSet();
        var files = new Dictionary<GitPath, GitPath>();
        foreach (var path in plan.Index.Entries.ToArray().Select(e => e.Path).Concat(written).Distinct())
        {
            if (!files.TryAdd(_folding.Fold(path), path) && files[_folding.Fold(path)] is var other && (written.Contains(path) || written.Contains(other)))
            {
                throw CreateCollision(path, other);
            }
        }

        // Two directories can be the same one: all their files are there. But a file cannot be a directory.
        var directories = new HashSet<(GitPath Name, bool IsWritten)>();
        foreach (var path in files.Values)
        {
            for (var directory = path.GetDirectory(); !directory.IsEmpty; directory = directory.GetDirectory())
            {
                var name = _folding.Fold(directory);
                if (files.TryGetValue(name, out var file) && (written.Contains(path) || written.Contains(file)))
                {
                    throw CreateCollision(path, file);
                }

                if (!directories.Add((name, written.Contains(path))))
                {
                    break;
                }
            }
        }

        static GitException CreateCollision(GitPath path, GitPath other) => new(
            $"'{Show(path)}' and '{Show(other)}' cannot both be written: their names are the same for the file system of the working directory.");
    }
}
