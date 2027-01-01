using GitEngineSharp.Objects;

namespace GitEngineSharp.Merging;

/// <summary>Decides what the merged tree has at each path that a side has changed.</summary>
/// <param name="input">What is being merged.</param>
/// <param name="table">The versions, once renames are resolved.</param>
/// <param name="files">Merges the contents.</param>
/// <param name="report">Receives the conflicts.</param>
internal sealed class EntryResolver(TreeMergeInput input, MergeTable table, FileMerger files, MergeReport report)
{
    private readonly Dictionary<GitPath, GitTreeEntry?> _results = [];

    // The directories of the merged tree that contain at least one of the files of the results.
    private readonly HashSet<GitPath> _directories = [];

    /// <summary>Resolves all the paths.</summary>
    /// <returns>What is at each path, or null if there is nothing.</returns>
    public IReadOnlyDictionary<GitPath, GitTreeEntry?> Resolve(CancellationToken cancellationToken)
    {
        AddFilesInPlaceOfDirectories(cancellationToken);

        // The content of a directory comes before a file that has its path: it tells whether the directory still exists.
        foreach (var entry in table.Entries.OrderByDescending(e => e.Path).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            Resolve(entry, cancellationToken);
        }

        return _results;
    }

    /// <summary>
    /// A file that follows a renamed directory can need a directory where there is a file that no side has changed. This file must then go
    /// elsewhere.
    /// </summary>
    private void AddFilesInPlaceOfDirectories(CancellationToken cancellationToken)
    {
        var seen = new HashSet<GitPath>();
        foreach (var entry in table.Entries.Where(e => Array.Exists(MergeSides.All, s => e[s] is not null)).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var directory in DirectoryRenames.GetSelfAndAbove(entry.Path.GetDirectory()).TakeWhile(seen.Add))
            {
                if (!table.TryGet(directory, out _)
                    && table.FindOriginal(MergeSide.Ours, directory, cancellationToken) is { Mode: not GitFileMode.Directory } file)
                {
                    var version = new GitFileVersion(directory, file.Mode, file.Id);
                    var unchanged = table.GetOrAdd(directory);
                    (unchanged.Base, unchanged[MergeSide.Ours], unchanged[MergeSide.Theirs]) = (version, version, version);
                }
            }
        }
    }

    private void Resolve(MergeEntry entry, CancellationToken cancellationToken)
    {
        switch (entry[MergeSide.Ours], entry[MergeSide.Theirs])
        {
            case (null, null):
                _results.TryAdd(entry.Path, null);

                // As in Git, the original version of a file that both sides renamed is not listed if a directory has taken its place.
                if (entry.HasPathConflict && !_directories.Contains(entry.Path))
                {
                    report.Add(entry.ToConflictedFile(entry.Path));
                }

                break;
            case ({ } ours, { } theirs):
                if (ours.Mode.HasSameType(theirs.Mode) || IsUnchanged(entry, ours) || IsUnchanged(entry, theirs))
                {
                    MergeFile(entry, ours, theirs, cancellationToken);
                }
                else
                {
                    SeparateTypes(entry, ours, theirs, cancellationToken);
                }

                break;
            case ({ } ours, null):
                ResolveSingle(entry, MergeSide.Ours, ours, cancellationToken);
                break;
            case (null, { } theirs):
                ResolveSingle(entry, MergeSide.Theirs, theirs, cancellationToken);
                break;
        }
    }

    private static bool IsUnchanged(MergeEntry entry, GitFileVersion version) =>
        !entry.IsReplaced && entry.Base is { } old && old.Id == version.Id && old.Mode == version.Mode;

    private void MergeFile(MergeEntry entry, GitFileVersion ours, GitFileVersion theirs, CancellationToken cancellationToken)
    {
        var merged = files.Merge(entry.Path, entry.Base, ours, theirs, isMergedAgain: false, cancellationToken);
        var side = FindFileSide(entry.Path, cancellationToken);
        var path = Place(entry.Path, side, cancellationToken);
        if (merged.Conflict is { } kind)
        {
            var description = kind switch
            {
                GitTreeConflictKind.Binary => "cannot be merged line by line",
                GitTreeConflictKind.Submodule => "is a submodule whose commit was changed by both sides",
                _ => "was changed in different ways by both sides",
            };
            report.Add(kind, path, $"'{path}' {description}.");
        }

        if (merged.Conflict is not null || entry.HasPathConflict)
        {
            report.Add(entry.ToConflictedFile(path));
        }
        else if (path != entry.Path)
        {
            // Only the place of the file must be decided: its content is that of the merge.
            var result = new MergeEntry(path) { [side] = entry[side]!.Value with { Mode = merged.Mode, Id = merged.Id } };
            report.Add(result.ToConflictedFile(path));
        }

        Write(path, merged.Mode, merged.Id);
    }

    /// <summary>Only one side has the file: it was added, or the other side deleted it.</summary>
    private void ResolveSingle(MergeEntry entry, MergeSide side, GitFileVersion version, CancellationToken cancellationToken)
    {
        var isUnchanged = IsUnchanged(entry, version);
        if (isUnchanged && !entry.HasPathConflict)
        {
            _results.TryAdd(entry.Path, null);
            return;
        }

        var path = Place(entry.Path, side, cancellationToken);

        // For a renamed file, Git does not report that only the mode was changed.
        var isDeleted = entry.Base is { } old && !isUnchanged && !(entry.HasPathConflict && old.Id == version.Id && !entry.IsReplaced);
        if (isDeleted)
        {
            report.Add(
                GitTreeConflictKind.ModifiedAndDeleted,
                path,
                $"'{path}' was deleted in {input.Labels[side.GetOther()]} and modified in {input.Labels[side]}.");
        }

        if (isDeleted || entry.HasPathConflict || path != entry.Path)
        {
            report.Add(entry.ToConflictedFile(path));
        }

        var result = input.IsAncestor && entry.Base is { } ancestor ? ancestor : version;
        Write(path, result.Mode, result.Id);
    }

    /// <summary>The two sides have a different type of thing at the same path: at least one of them must go elsewhere.</summary>
    private void SeparateTypes(MergeEntry entry, GitFileVersion ours, GitFileVersion theirs, CancellationToken cancellationToken)
    {
        if (input.IsAncestor)
        {
            if (entry.Base is { } ancestor)
            {
                Write(Place(entry.Path, MergeSide.Ours, cancellationToken), ancestor.Mode, ancestor.Id);
            }
            else
            {
                _results.TryAdd(entry.Path, null);
            }

            return;
        }

        // A file leaves its place to a link or a submodule.
        var movesOurs = ours.Mode.IsRegular() || !theirs.Mode.IsRegular();
        var movesTheirs = !ours.Mode.IsRegular();
        report.Add(
            GitTreeConflictKind.DifferentTypes,
            entry.Path,
            $"'{entry.Path}' is not of the same type in {input.Labels.Ours} and {input.Labels.Theirs}. Both are kept, under different names.");
        Separate(MergeSide.Theirs, theirs, movesTheirs);
        Separate(MergeSide.Ours, ours, movesOurs);
        _results.TryAdd(entry.Path, null);

        void Separate(MergeSide side, GitFileVersion version, bool moves)
        {
            var path = moves ? FindFreePath(entry.Path, side, cancellationToken) : Place(entry.Path, side, cancellationToken);
            var part = new MergeEntry(path) { [side] = version, Base = entry.Base is { } old && old.Mode.HasSameType(version.Mode) ? old : null };
            report.Add(part.ToConflictedFile(path));
            Write(path, version.Mode, version.Id);
        }
    }

    /// <summary>Finds where to write a file: elsewhere if the merged tree has a directory at its path.</summary>
    private GitPath Place(GitPath path, MergeSide side, CancellationToken cancellationToken)
    {
        if (!_directories.Contains(path))
        {
            return path;
        }

        _results.TryAdd(path, null);
        var newPath = FindFreePath(path, side, cancellationToken);
        report.Add(
            GitTreeConflictKind.FileAndDirectory,
            newPath,
            [path],
            $"The file '{path}' of {input.Labels[side]} is now '{newPath}', because there is a directory at its place.");
        return newPath;
    }

    /// <summary>Finds which side has a file at a path, when both have a version of it: a side can have renamed it, and the other one can have a directory.</summary>
    private MergeSide FindFileSide(GitPath path, CancellationToken cancellationToken) =>
        table.FindOriginal(MergeSide.Ours, path, cancellationToken) is { Mode: not GitFileMode.Directory } ? MergeSide.Ours : MergeSide.Theirs;

    /// <summary>Adds the name of a side to a path, and a number if this is not enough.</summary>
    private GitPath FindFreePath(GitPath path, MergeSide side, CancellationToken cancellationToken)
    {
        var start = new GitPath($"~{input.Labels[side].Replace('/', '_')}");
        var candidate = Append(path, start);
        for (var number = 0; IsUsed(candidate); number++)
        {
            candidate = Append(path, new GitPath($"{start}_{number}"));
        }

        return candidate;

        static GitPath Append(GitPath path, GitPath end) => new((byte[])[.. path.Bytes, .. end.Bytes]);

        bool IsUsed(GitPath candidate) =>
            table.TryGet(candidate, out _) || _results.ContainsKey(candidate) || _directories.Contains(candidate)
            || Array.Exists(MergeSides.All, s => table.FindOriginal(s, candidate, cancellationToken) is not null);
    }

    private void Write(GitPath path, GitFileMode mode, ObjectId id)
    {
        _results[path] = new GitTreeEntry(path.GetName(), mode, id);
        foreach (var directory in DirectoryRenames.GetSelfAndAbove(path.GetDirectory()))
        {
            if (!_directories.Add(directory))
            {
                break;
            }
        }
    }
}
