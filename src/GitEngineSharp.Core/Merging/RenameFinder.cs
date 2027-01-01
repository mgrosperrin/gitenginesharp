using GitEngineSharp.Diff;

namespace GitEngineSharp.Merging;

/// <summary>Finds what each side has renamed, and moves the files that must follow a directory renamed by the other side.</summary>
/// <param name="repository">The repository, with what the merge creates.</param>
/// <param name="settings">The settings of the merge.</param>
/// <param name="input">What is being merged.</param>
/// <param name="table">What each side has changed. The files that follow a directory are moved there.</param>
/// <param name="report">Receives what cannot be decided.</param>
internal sealed class RenameFinder(
    GitRepository repository, MergeSettings settings, TreeMergeInput input, MergeTable table, MergeReport report)
{
    public IReadOnlyList<MergeRename> Find(CancellationToken cancellationToken)
    {
        if (!settings.DetectRenames)
        {
            return [];
        }

        var ours = CreateChanges(MergeSide.Ours, cancellationToken);
        var theirs = CreateChanges(MergeSide.Theirs, cancellationToken);

        // These directories count even if no file follows them: among files with the same content, this decides which one was renamed.
        var directories = DirectoryRenames.FindConcerned(ours, theirs);
        ours = ours with { Changes = Detect(MergeSide.Ours, ours.RemovedDirectories, directories, cancellationToken) };
        theirs = theirs with { Changes = Detect(MergeSide.Theirs, theirs.RemovedDirectories, directories, cancellationToken) };

        // As in Git, files do not follow directories in an ancestor.
        var followsDirectories = !input.IsAncestor && settings.DirectoryRenames != GitDirectoryRenameBehavior.Ignore;
        var moves = followsDirectories ? FollowDirectories(ours, theirs, cancellationToken) : [];
        return [.. GetRenames(MergeSide.Ours, ours), .. GetRenames(MergeSide.Theirs, theirs)];

        // By following a directory, a renamed file can come back to its path.
        IEnumerable<MergeRename> GetRenames(MergeSide side, MergeSideChanges changes) =>
            changes.Changes.Where(c => c.Kind == GitChangeKind.Renamed)
                .Select(c => new MergeRename(side, c.Old!.Value.Path, moves.GetValueOrDefault((side, c.Path), c.Path)))
                .Where(r => r.OldPath != r.NewPath);
    }

    /// <summary>Gathers what must be known of a side before looking for renames.</summary>
    private MergeSideChanges CreateChanges(MergeSide side, CancellationToken cancellationToken)
    {
        var changes = table.GetChanges(side);
        var known = new HashSet<GitPath>();
        var removed = new HashSet<GitPath>();
        foreach (var change in changes.Where(c => c.New is null))
        {
            // The directories above one that still exists exist too.
            foreach (var directory in DirectoryRenames.GetSelfAndAbove(change.Path.GetDirectory()).TakeWhile(known.Add))
            {
                if (table.FindOriginal(side, directory, cancellationToken)?.Mode == GitFileMode.Directory)
                {
                    break;
                }

                removed.Add(directory);
            }
        }

        var added = changes.Where(c => c.Old is null && table[c.Path][side.GetOther()] is null).Select(c => c.Path).ToList();
        return new MergeSideChanges(changes, removed, added);
    }

    /// <summary>
    /// Finds the renames of a side. Like Git, looks only for the files that the other side has changed or deleted, and for those that can tell
    /// where a directory went. The others are deleted on this side, whatever their new path is.
    /// </summary>
    private IReadOnlyList<GitFileChange> Detect(
        MergeSide side, IReadOnlySet<GitPath> removedDirectories, IReadOnlySet<GitPath> directories, CancellationToken cancellationToken)
    {
        var changes = table.GetChanges(side);
        if (!changes.Any(c => c.New is null && IsNeeded(c.Path)))
        {
            return changes;
        }

        var renameSettings = new RenameSettings(FindsCopies: false, settings.Options.MinimumSimilarity, settings.RenameLimit, IgnoresEmptyFiles: true);
        var detector = new RenameDetector(repository, renameSettings, hints: new RenameHints(IsNeeded, removedDirectories));

        // Among files with the same content, Git handles last those of the directories that the other side has not changed.
        var ordered = changes
            .OrderBy(c => !IsConcerned(c.Path) && table.IsInUnchangedDirectory(side.GetOther(), c.Path, cancellationToken))
            .ToList();
        var result = detector.Detect(ordered, cancellationToken);
        report.IsRenameDetectionLimited |= detector.IsLimited;
        return result;

        bool IsNeeded(GitPath path)
        {
            var entry = table[path];
            return entry[side.GetOther()] is not { } other
                || entry.Base is not { } old || other.Id != old.Id || other.Mode != old.Mode
                || IsConcerned(path);
        }

        bool IsConcerned(GitPath path) => DirectoryRenames.GetSelfAndAbove(path.GetDirectory()).Any(directories.Contains);
    }

    /// <summary>Moves the files whose directory was renamed by the other side.</summary>
    /// <returns>The new path of each of them.</returns>
    private Dictionary<(MergeSide Side, GitPath Path), GitPath> FollowDirectories(
        MergeSideChanges ours, MergeSideChanges theirs, CancellationToken cancellationToken)
    {
        var (ourRenames, theirRenames) = DirectoryRenames.Find(ours, theirs, cancellationToken);
        foreach (var directory in ourRenames.Undecided.Union(theirRenames.Undecided))
        {
            report.Add(
                GitTreeConflictKind.DirectorySplit,
                directory,
                $"The files of the directory '{directory}' were moved to several ones, without a majority. The files added to it stay there.");
        }

        var (ourPaths, theirPaths) = (GetNewPaths(ours), GetNewPaths(theirs));
        var ourMoves = DirectoryMove.Find(ourPaths, ourRenames, theirPaths, theirRenames, (_, target) => IsInTheWay(MergeSide.Ours, target));
        var theirMoves = DirectoryMove.Find(theirPaths, theirRenames, ourPaths, ourRenames, (_, target) => IsInTheWay(MergeSide.Theirs, target));
        var moved = new Dictionary<(MergeSide Side, GitPath Path), GitPath>();
        Apply(MergeSide.Ours, ourMoves);
        Apply(MergeSide.Theirs, theirMoves);
        return moved;

        static List<GitPath> GetNewPaths(MergeSideChanges side) =>
            [.. side.Changes.Where(c => c.Kind is GitChangeKind.Added or GitChangeKind.Renamed).Select(c => c.Path)];

        bool IsInTheWay(MergeSide side, GitPath path) => table.FindOriginal(side, path, cancellationToken) is not null;

        void Apply(MergeSide side, IReadOnlyList<DirectoryMove> moves)
        {
            foreach (var move in moves.Where(m => m.Status == DirectoryMoveStatus.Moved))
            {
                Move(side, move);
                moved.Add((side, move.Path), move.NewPath);
            }

            Report(moves, DirectoryMoveStatus.InTheWay, GitTreeConflictKind.DirectoryRenameBlocked, "something else is already there");
            Report(moves, DirectoryMoveStatus.SeveralFiles, GitTreeConflictKind.DirectoryRenameToSamePath, "several ones would go there");
        }
    }

    private void Move(MergeSide side, DirectoryMove move)
    {
        var from = table[move.Path];
        var to = table.GetOrAdd(move.NewPath);
        to[side] = from[side];
        from[side] = null;
        report.Add(new GitRelocatedFile(move.Path, move.NewPath));
        if (settings.DirectoryRenames == GitDirectoryRenameBehavior.Conflict)
        {
            to.HasPathConflict = true;
            report.Add(
                GitTreeConflictKind.DirectoryRenameToConfirm,
                move.NewPath,
                [move.Path],
                $"'{move.Path}', from {input.Labels[side]}, was moved to '{move.NewPath}', because {input.Labels[side.GetOther()]} has renamed its directory.");
        }
    }

    private void Report(IReadOnlyList<DirectoryMove> moves, DirectoryMoveStatus status, GitTreeConflictKind kind, string reason)
    {
        foreach (var group in moves.Where(m => m.Status == status).GroupBy(m => m.NewPath, m => m.Path))
        {
            report.Add(
                kind,
                group.Key,
                [.. group],
                $"Files stay in a directory that was renamed: they should go to '{group.Key}', but {reason}. They are: {string.Join(", ", group)}.");
        }
    }
}
