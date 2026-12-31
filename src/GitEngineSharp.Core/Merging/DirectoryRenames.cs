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
        var ourDestinations = FindDestinations(ours, theirs);
        var theirDestinations = FindDestinations(theirs, ours);

        var parents = ourDestinations.Union(theirDestinations).ToHashSet();
        var ourRenames = Decide(CountVotes(ours, ourDestinations, parents, cancellationToken));
        var theirRenames = Decide(CountVotes(theirs, theirDestinations, parents, cancellationToken));
        foreach (var directory in ourRenames._newDirectories.Keys.Intersect(theirRenames._newDirectories.Keys).ToList())
        {
            ourRenames._newDirectories.Remove(directory);
            theirRenames._newDirectories.Remove(directory);
        }

        return (ourRenames, theirRenames);
    }

    /// <summary>
    /// Finds the directories for which the renames of files must be known. As observed in Git, what is inside is looked at too, on both sides.
    /// </summary>
    public static IReadOnlySet<GitPath> FindConcerned(MergeSideChanges ours, MergeSideChanges theirs) =>
        FindDestinations(ours, theirs).Union(FindDestinations(theirs, ours)).ToHashSet();

    /// <summary>Whether a directory was renamed.</summary>
    public bool Contains(GitPath directory) => _newDirectories.ContainsKey(directory);

    /// <summary>Finds where a file of the other side should go: the nearest directory that was renamed decides.</summary>
    /// <returns>The new directory and the new path, or null if the file stays where it is.</returns>
    public (GitPath NewDirectory, GitPath NewPath)? Find(GitPath path)
    {
        foreach (var directory in GetSelfAndAbove(path.GetDirectory()))
        {
            if (_newDirectories.TryGetValue(directory, out var newDirectory))
            {
                var rest = path.Bytes[(directory.Bytes.Length + 1)..];
                return (newDirectory, new GitPath(newDirectory.IsEmpty ? rest.ToArray() : [.. newDirectory.Bytes, (byte)'/', .. rest]));
            }
        }

        return null;
    }

    /// <summary>The directories that a side no longer has, and to which the other one has added files: only these must be known.</summary>
    private static HashSet<GitPath> FindDestinations(MergeSideChanges side, MergeSideChanges other) =>
        [.. other.AddedPaths.Select(p => p.GetDirectory()).Where(side.RemovedDirectories.Contains)];

    /// <summary>Each renamed file votes for the new place of its directory, and sometimes of those above.</summary>
    /// <returns>For each old and new directory, the number of files.</returns>
    private static Dictionary<(GitPath Old, GitPath New), int> CountVotes(
        MergeSideChanges side, HashSet<GitPath> destinations, HashSet<GitPath> parents, CancellationToken cancellationToken)
    {
        // Files that moved together are handled together.
        var moves = side.Changes.Where(c => c.Kind == GitChangeKind.Renamed)
            .CountBy(c => (Old: c.Old!.Value.Path.GetDirectory(), New: c.New!.Value.Path.GetDirectory()));
        var votes = new Dictionary<(GitPath Old, GitPath New), int>();
        foreach (var (move, count) in moves)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var above = GetMovesAbove(move.Old, move.New).Where(m => destinations.Contains(m.Old));
            var isNeeded = side.RemovedDirectories.Contains(move.Old) && GetSelfAndAbove(move.Old).Any(parents.Contains);
            foreach (var vote in isNeeded ? above.Prepend(move) : above)
            {
                votes[vote] = votes.GetValueOrDefault(vote) + count;
            }
        }

        return votes;
    }

    /// <summary>Follows the majority. Without one, a directory is undecided.</summary>
    private static DirectoryRenames Decide(Dictionary<(GitPath Old, GitPath New), int> votes)
    {
        var result = new DirectoryRenames();
        var undecided = new List<GitPath>();
        foreach (var choices in votes.GroupBy(v => v.Key.Old, v => (v.Key.New, Count: v.Value)))
        {
            var best = choices.OrderByDescending(c => c.Count).Take(2).ToList();
            if (best.Count == 2 && best[0].Count == best[1].Count)
            {
                undecided.Add(choices.Key);
            }
            else
            {
                result._newDirectories.Add(choices.Key, best[0].New);
            }
        }

        undecided.Sort();
        result.Undecided = undecided;
        return result;
    }

    /// <summary>
    /// The moves that explain that of a directory: if "a/b/c" became "x/b/c", then "a/b" became "x/b", and "a" became "x". The names that
    /// are the same at the end are removed one by one.
    /// </summary>
    public static IEnumerable<(GitPath Old, GitPath New)> GetMovesAbove(GitPath oldDirectory, GitPath newDirectory) =>
        GetSelfAndAbove(oldDirectory).Zip(GetSelfAndAbove(newDirectory))
            .TakeWhile(m => m.First.GetName() == m.Second.GetName())
            .Select(m => (m.First.GetDirectory(), m.Second.GetDirectory()));

    /// <summary>Lists a directory and those that contain it, except the root.</summary>
    public static IEnumerable<GitPath> GetSelfAndAbove(GitPath directory)
    {
        for (; !directory.IsEmpty; directory = directory.GetDirectory())
        {
            yield return directory;
        }
    }
}
