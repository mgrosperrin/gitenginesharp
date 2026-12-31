namespace GitEngineSharp.Merging;

/// <summary>
/// The directories that one side of a merge has renamed. Git does not record it: when a directory no longer exists and most of its files
/// are now in another one, the files that the other side adds to it must follow them.
/// </summary>
internal sealed class DirectoryRenames
{
    private readonly Dictionary<GitPath, GitPath> _newDirectories = [];

    private DirectoryRenames()
    {
    }

    /// <summary>The directories whose files went to several others, without a majority. Git reports a conflict for each of them.</summary>
    public IReadOnlyList<GitPath> Undecided { get; private set; } = [];

    /// <summary>
    /// Finds the directories that each side has renamed. A directory that both sides have renamed is forgotten: each file stays where
    /// it is.
    /// </summary>
    public static (DirectoryRenames Ours, DirectoryRenames Theirs) Find(MergeSideChanges ours, MergeSideChanges theirs, CancellationToken cancellationToken)
    {
        // Only a directory to which the other side has added a file matters, with those that it contains, even on the other side.
        var (ourTargets, theirTargets) = (GetTargets(ours, theirs), GetTargets(theirs, ours));
        var relevant = ourTargets.Union(theirTargets).ToHashSet();
        var ourRenames = Find(ours, ourTargets, relevant, cancellationToken);
        var theirRenames = Find(theirs, theirTargets, relevant, cancellationToken);
        foreach (var directory in ourRenames._newDirectories.Keys.Where(theirRenames.Contains).ToList())
        {
            ourRenames._newDirectories.Remove(directory);
            theirRenames._newDirectories.Remove(directory);
        }

        return (ourRenames, theirRenames);

        static HashSet<GitPath> GetTargets(MergeSideChanges side, MergeSideChanges other) =>
            [.. other.AddedPaths.Select(p => p.GetDirectory()).Where(side.RemovedDirectories.Contains)];
    }

    /// <summary>Whether a directory was renamed.</summary>
    public bool Contains(GitPath directory) => _newDirectories.ContainsKey(directory);

    /// <summary>Finds where a file of the other side should go: the nearest directory that was renamed decides.</summary>
    /// <returns>The new directory and the new path, or null if the file stays where it is.</returns>
    public (GitPath NewDirectory, GitPath NewPath)? Find(GitPath path)
    {
        for (var directory = path.GetDirectory(); !directory.IsEmpty; directory = directory.GetDirectory())
        {
            if (_newDirectories.TryGetValue(directory, out var newDirectory))
            {
                var rest = path.Bytes[(directory.Bytes.Length + 1)..];
                return (newDirectory, new GitPath(newDirectory.IsEmpty ? rest.ToArray() : [.. newDirectory.Bytes, (byte)'/', .. rest]));
            }
        }

        return null;
    }

    private static DirectoryRenames Find(
        MergeSideChanges side, HashSet<GitPath> targets, HashSet<GitPath> relevant, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<GitPath, Dictionary<GitPath, int>>();
        foreach (var change in side.Changes.Where(c => c.Kind == GitChangeKind.Renamed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Count(change.Old!.Value.Path.GetDirectory(), change.New!.Value.Path.GetDirectory());
        }

        var result = new DirectoryRenames();
        var undecided = new List<GitPath>();
        foreach (var (directory, destinations) in counts)
        {
            var highest = destinations.Values.Max();
            if (destinations.Where(d => d.Value == highest).Take(2).ToList() is [var single])
            {
                result._newDirectories.Add(directory, single.Key);
            }
            else
            {
                undecided.Add(directory);
            }
        }

        undecided.Sort();
        result.Undecided = undecided;
        return result;

        // A renamed file counts for its directory, and for those above as long as the names at the end are the same: from "a/b/c/file" to
        // "x/b/c/file", "a/b/c" became "x/b/c", "a/b" became "x/b" and "a" became "x".
        void Count(GitPath oldDirectory, GitPath newDirectory)
        {
            for (var isParent = true; side.RemovedDirectories.Contains(oldDirectory); isParent = false)
            {
                // As in Git, a directory that only matters because of one above it gets the files that it contains directly.
                var isTarget = targets.Contains(oldDirectory);
                if (!isTarget && !IsInside(oldDirectory, relevant))
                {
                    return;
                }

                if (isTarget || isParent)
                {
                    if (!counts.TryGetValue(oldDirectory, out var destinations))
                    {
                        counts.Add(oldDirectory, destinations = []);
                    }

                    destinations[newDirectory] = destinations.GetValueOrDefault(newDirectory) + 1;
                }

                if (newDirectory.IsEmpty || oldDirectory.GetName() != newDirectory.GetName())
                {
                    return;
                }

                (oldDirectory, newDirectory) = (oldDirectory.GetDirectory(), newDirectory.GetDirectory());
            }
        }
    }

    private static bool IsInside(GitPath directory, HashSet<GitPath> directories)
    {
        while (!directory.IsEmpty)
        {
            directory = directory.GetDirectory();
            if (directories.Contains(directory))
            {
                return true;
            }
        }

        return false;
    }
}
