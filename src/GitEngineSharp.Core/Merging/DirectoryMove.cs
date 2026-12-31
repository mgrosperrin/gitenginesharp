namespace GitEngineSharp.Merging;

/// <summary>What to do with a file that is in a directory that the other side has renamed.</summary>
internal enum DirectoryMoveStatus
{
    /// <summary>The file follows its directory.</summary>
    Moved,

    /// <summary>The file stays, because its own side has renamed the new directory. This is not a conflict.</summary>
    RenamedAgain,

    /// <summary>The file stays, because something is already at the new path. This is a conflict.</summary>
    InTheWay,

    /// <summary>The file stays, because several files would go to the new path. This is a conflict.</summary>
    SeveralFiles,
}

/// <summary>A file in a directory that the other side has renamed.</summary>
/// <param name="Path">The path that its side gave to it.</param>
/// <param name="NewPath">The path in the renamed directory.</param>
/// <param name="Status">Whether it goes there.</param>
internal readonly record struct DirectoryMove(GitPath Path, GitPath NewPath, DirectoryMoveStatus Status)
{
    /// <summary>Finds the files of one side that must follow the directories renamed by the other side.</summary>
    /// <param name="paths">The files that this side has added, and the new paths of those that it has renamed.</param>
    /// <param name="renames">The directories renamed by this side, without those that both have renamed.</param>
    /// <param name="otherPaths">The same files on the other side.</param>
    /// <param name="otherRenames">The directories renamed by the other side.</param>
    /// <param name="isInTheWay">Whether a file, given by its path and its new one, would replace something.</param>
    /// <returns>The files that are in a renamed directory, in the order of <paramref name="paths"/>.</returns>
    public static IReadOnlyList<DirectoryMove> Find(
        IReadOnlyCollection<GitPath> paths,
        DirectoryRenames renames,
        IEnumerable<GitPath> otherPaths,
        DirectoryRenames otherRenames,
        Func<GitPath, GitPath, bool> isInTheWay)
    {
        // A path to which the other side sends one of its files does not move in turn.
        var otherTargets = otherPaths.Select(renames.Find).OfType<(GitPath, GitPath NewPath)>().Select(m => m.NewPath).ToHashSet();
        var counts = paths.Select(otherRenames.Find).OfType<(GitPath, GitPath NewPath)>()
            .GroupBy(m => m.NewPath).ToDictionary(g => g.Key, g => g.Count());
        var conflicts = new Dictionary<GitPath, DirectoryMoveStatus>();
        var result = new List<DirectoryMove>();
        foreach (var path in paths)
        {
            if (otherTargets.Contains(path) || otherRenames.Find(path) is not var (newDirectory, newPath))
            {
                continue;
            }

            if (renames.Contains(newDirectory))
            {
                result.Add(new DirectoryMove(path, newPath, DirectoryMoveStatus.RenamedAgain));
                continue;
            }

            // The first file that cannot move decides for all those that would go to the same path.
            if (!conflicts.TryGetValue(newPath, out var status))
            {
                status = isInTheWay(path, newPath) ? DirectoryMoveStatus.InTheWay
                    : counts[newPath] > 1 ? DirectoryMoveStatus.SeveralFiles
                    : DirectoryMoveStatus.Moved;
                conflicts.Add(newPath, status);
            }

            result.Add(new DirectoryMove(path, newPath, status));
        }

        return result;
    }
}
