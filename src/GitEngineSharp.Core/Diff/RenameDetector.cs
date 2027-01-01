using GitEngineSharp.Objects;

namespace GitEngineSharp.Diff;

/// <summary>
/// Finds the files that were renamed or copied, among those that were deleted and added. The result is that of Git: same contents
/// first, then similar contents with the same name in different directories, then the most similar contents.
/// </summary>
/// <param name="repository">The repository of the files.</param>
/// <param name="settings">What to look for.</param>
/// <param name="maxHeldLength">
/// The memory for what must be remembered of the original files. If it is not enough, the new files are read several times.
/// </param>
/// <param name="hints">For a merge, what helps to find only the useful renames.</param>
internal sealed class RenameDetector(
    GitRepository repository, RenameSettings settings, long maxHeldLength = 256 * 1024 * 1024, RenameHints? hints = null)
{
    /// <summary>How many files with the same content are considered to find one with the same name.</summary>
    private const int MaxSameContents = 100;

    private readonly int _minimumScore = settings.MinimumSimilarity * (ContentFingerprint.MaxScore / 100);
    private readonly List<Source> _sources = [];
    private readonly List<Destination> _destinations = [];

    /// <summary>Whether some files were not compared, because they were too many or too large.</summary>
    public bool IsLimited { get; private set; }

    /// <summary>Replaces some additions and deletions by renames and copies. Can only be called once.</summary>
    /// <param name="changes">Changes without any rename. Their order is kept.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitObjectNotFoundException">A file is not in the repository.</exception>
    /// <exception cref="GitException">A file is corrupted.</exception>
    public IReadOnlyList<GitFileChange> Detect(IReadOnlyList<GitFileChange> changes, CancellationToken cancellationToken)
    {
        var sources = new Dictionary<GitFileChange, Source>(ReferenceEqualityComparer.Instance);
        var destinations = new Dictionary<GitFileChange, Destination>(ReferenceEqualityComparer.Instance);
        var emptyId = ObjectHeader.ComputeId(GitObjectType.Blob, [], repository.HashAlgorithm);
        foreach (var change in changes)
        {
            if (settings.IgnoresEmptyFiles && (change.Old ?? change.New)!.Value.Id == emptyId)
            {
                continue;
            }

            if (change.Old is not { } old)
            {
                var destination = new Destination(change.New!.Value);
                destinations.Add(change, destination);
                _destinations.Add(destination);
            }
            else if (change.New is null || settings.FindsCopies)
            {
                var source = new Source(old, isKept: change.New is not null);
                sources.Add(change, source);
                _sources.Add(source);
            }
        }

        if (_sources.Count > 0 && _destinations.Count > 0)
        {
            MatchSameContents(cancellationToken);
            foreach (var destination in _destinations.Where(d => d.Source is not null))
            {
                hints?.Add(destination.Source!.File.Path, destination.File.Path);
            }

            _sources.RemoveAll(s => hints?.IsNeeded(s.File.Path) == false);
            if (_minimumScore < ContentFingerprint.MaxScore)
            {
                MatchSimilarContents(cancellationToken);
            }
        }

        return [.. changes.Select(Replace).OfType<GitFileChange>()];

        GitFileChange? Replace(GitFileChange change)
        {
            if (destinations.TryGetValue(change, out var destination) && destination.Source is { } source)
            {
                // The last file that comes from one that no longer exists is the renamed one.
                source.RemainingUses--;
                return new GitFileChange(
                    source.RemainingUses > 0 ? GitChangeKind.Copied : GitChangeKind.Renamed, source.File, change.New, GetPercentage(destination.Score));
            }

            return change.New is null && sources.TryGetValue(change, out var deleted) && deleted.IsUsed ? null : change;
        }
    }

    private static int GetPercentage(int score) => score * 100 / ContentFingerprint.MaxScore;

    private void MatchSameContents(CancellationToken cancellationToken)
    {
        // Used sources are removed, so that many identical files do not take a quadratic time.
        var sources = new Dictionary<(ObjectId, GitFileMode), LinkedList<Source>>();
        foreach (var source in _sources)
        {
            var key = GetKey(source.File);
            if (!sources.TryGetValue(key, out var list))
            {
                sources.Add(key, list = []);
            }

            list.AddLast(source);
        }

        foreach (var destination in _destinations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sources.TryGetValue(GetKey(destination.File), out var list) || FindBest(list, destination) is not { } best)
            {
                continue;
            }

            destination.SetSource(best.Value, ContentFingerprint.MaxScore);
            if (!settings.FindsCopies)
            {
                list.Remove(best);
            }
        }

        // A regular file can become executable, but nothing else changes its type.
        static (ObjectId, GitFileMode) GetKey(GitFileVersion file) => (file.Id, IsRegular(file) ? GitFileMode.File : file.Mode);
    }

    /// <summary>Prefers a source that is not used yet and has the same name, then one that has a single of these qualities.</summary>
    private static LinkedListNode<Source>? FindBest(LinkedList<Source> sources, Destination destination)
    {
        LinkedListNode<Source>? best = null;
        var bestRank = -1;
        var node = sources.First;
        for (var i = 0; i < MaxSameContents && node is not null && bestRank < 2; i++, node = node.Next)
        {
            var rank = (node.Value.IsUsed ? 0 : 1) + (node.Value.Name == destination.Name ? 1 : 0);
            if (rank > bestRank)
            {
                (best, bestRank) = (node, rank);
            }
        }

        return best;
    }

    private void MatchSimilarContents(CancellationToken cancellationToken)
    {
        if (!settings.FindsCopies)
        {
            MatchSameNames(cancellationToken);
        }

        var sources = _sources.Where(s => settings.FindsCopies || !s.IsUsed).ToList();
        var destinations = _destinations.Where(d => d.Source is null).ToList();
        if (settings.Limit > 0 && (long)sources.Count * destinations.Count > (long)settings.Limit * settings.Limit)
        {
            IsLimited = true;
            return;
        }

        // The most similar files first. Between equal pairs, those that have the same name, then the order of the new files decide.
        var pairs = FindBestSources(sources, destinations, cancellationToken)
            .SelectMany((best, i) => best.Items.Select(item => (Index: i, Item: item)))
            .Where(p => p.Item.Score >= _minimumScore)
            .OrderByDescending(p => p.Item.Score).ThenByDescending(p => p.Item.HasSameName)
            .ThenBy(p => p.Index).ThenBy(p => p.Item.Place)
            .Select(p => (Destination: destinations[p.Index], p.Item))
            .ToList();
        Match(canCopy: false);
        if (settings.FindsCopies)
        {
            Match(canCopy: true);
        }

        void Match(bool canCopy)
        {
            foreach (var (destination, item) in pairs)
            {
                if (destination.Source is null && (canCopy || !item.Source.IsUsed))
                {
                    destination.SetSource(item.Source, item.Score);
                }
            }
        }
    }

    /// <summary>
    /// Compares the files whose name was deleted from one directory and added to another one, if it is unique on both sides or if the new
    /// directory can be guessed. This requires a higher similarity, since what follows could find a better source.
    /// </summary>
    private void MatchSameNames(CancellationToken cancellationToken)
    {
        var minimumScore = _minimumScore + ((ContentFingerprint.MaxScore - _minimumScore) / 2);
        var sources = _sources.Where(s => !s.IsUsed).ToList();
        var destinations = _destinations.Where(d => d.Source is null).DistinctBy(d => d.File.Path).ToDictionary(d => d.File.Path);
        var destinationsByName = destinations.Values.ToLookup(d => d.Name);
        var sourceCounts = sources.CountBy(s => s.Name).ToDictionary();
        foreach (var source in sources)
        {
            if (FindDestination(source) is not { Source: null } destination)
            {
                continue;
            }

            if (CanCompare(source, destination, minimumScore))
            {
                var score = ContentFingerprint.Compare(
                    Read(source, cancellationToken), Read(destination, cancellationToken), minimumScore);
                if (score >= minimumScore)
                {
                    destination.SetSource(source, score);
                }
            }
        }

        Destination? FindDestination(Source source)
        {
            if (sourceCounts[source.Name] == 1 && destinationsByName[source.Name].Take(2).ToList() is [var single])
            {
                return single;
            }

            return hints?.GuessNewPath(source.File.Path) is { } newPath && destinations.TryGetValue(newPath, out var destination) ? destination : null;
        }
    }

    /// <summary>Compares each destination with each source, and keeps the best sources of each one.</summary>
    private BestSources[] FindBestSources(List<Source> sources, List<Destination> destinations, CancellationToken cancellationToken)
    {
        var results = destinations.Select(_ => new BestSources()).ToArray();
        for (var start = 0; start < sources.Count;)
        {
            // Files that cannot be similar to any other are not read.
            var held = new List<ContentFingerprint?>();
            for (var length = 0L; start + held.Count < sources.Count && length < maxHeldLength;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = sources[start + held.Count];
                var fingerprint = destinations.Exists(d => CanCompare(source, d, _minimumScore)) ? Read(source, cancellationToken) : null;
                length += fingerprint?.Size ?? 0;
                held.Add(fingerprint);
            }

            for (var i = 0; i < destinations.Count; i++)
            {
                var destination = destinations[i];
                ContentFingerprint? content = null;
                for (var j = 0; j < held.Count; j++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = sources[start + j];
                    var score = 0;
                    if (held[j] is { } other && CanCompare(source, destination, _minimumScore))
                    {
                        content ??= Read(destination, cancellationToken);
                        score = ContentFingerprint.Compare(other, content, _minimumScore);
                    }

                    results[i].Add(source, score, source.Name == destination.Name);
                }
            }

            start += held.Count;
        }

        return results;
    }

    /// <summary>
    /// Whether two files can be similar enough, from what is known without reading them. Links and submodules can only be renamed without
    /// any other change.
    /// </summary>
    private bool CanCompare(ComparedFile left, ComparedFile right, int minimumScore)
    {
        if (!IsRegular(left.File) || !IsRegular(right.File)
            || !ContentFingerprint.CanReach(GetLength(left), GetLength(right), minimumScore))
        {
            return false;
        }

        var isTooLarge = Math.Max(GetLength(left), GetLength(right)) > ContentFingerprint.MaxContentLength;
        IsLimited |= isTooLarge;
        return !isTooLarge;
    }

    private long GetLength(ComparedFile file) => file.Length ??= repository.ReadLength(file.File.Id);

    private ContentFingerprint Read(ComparedFile file, CancellationToken cancellationToken) =>
        ContentFingerprint.Create(repository.ReadBlob(file.File.Id, cancellationToken).Content.Span, cancellationToken);

    private static bool IsRegular(GitFileVersion file) => file.Mode is GitFileMode.File or GitFileMode.Executable;

    internal abstract class ComparedFile(GitFileVersion file)
    {
        public GitFileVersion File { get; } = file;

        public GitPath Name { get; } = file.Path.GetName();

        /// <summary>The announced size, once it is known.</summary>
        public long? Length { get; set; }
    }

    /// <summary>A file that may have been renamed or copied.</summary>
    /// <param name="file">The file.</param>
    /// <param name="isKept">Whether something still exists at its path.</param>
    internal sealed class Source(GitFileVersion file, bool isKept) : ComparedFile(file)
    {
        /// <summary>The number of files that come from it, including itself if it is kept.</summary>
        public int RemainingUses { get; set; } = isKept ? 1 : 0;

        public bool IsUsed { get; set; } = isKept;
    }

    /// <summary>A new file, which may come from another one.</summary>
    private sealed class Destination(GitFileVersion file) : ComparedFile(file)
    {
        public Source? Source { get; private set; }

        public int Score { get; private set; }

        public void SetSource(Source source, int score)
        {
            (Source, Score) = (source, score);
            source.RemainingUses++;
            source.IsUsed = true;
        }
    }
}
