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
internal sealed class RenameDetector(GitRepository repository, RenameSettings settings, long maxHeldLength = 256 * 1024 * 1024)
{
    /// <summary>How many files with the same content are considered to find one with the same name.</summary>
    private const int MaxSameContents = 100;

    private readonly int _minimumScore = settings.MinimumSimilarity * (ContentFingerprint.MaxScore / 100);
    private readonly List<Source> _sources = [];
    private readonly List<Destination> _destinations = [];

    /// <summary>Whether there were too many files to compare all of them.</summary>
    public bool IsLimited { get; private set; }

    /// <summary>Replaces some additions and deletions by renames and copies. Can only be called once.</summary>
    /// <param name="changes">Changes without any rename. Their order is kept.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitObjectNotFoundException">A file is not in the repository.</exception>
    /// <exception cref="GitException">A file is corrupted or exceeds 1 GB.</exception>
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
        IsLimited = settings.Limit > 0 && (long)sources.Count * destinations.Count > (long)settings.Limit * settings.Limit;
        if (sources.Count == 0 || destinations.Count == 0 || IsLimited)
        {
            return;
        }

        // The sort is stable: between equal candidates, the order of the files decides.
        var candidates = FindCandidates(sources, destinations, cancellationToken)
            .SelectMany((c, i) => c.Items.Select(item => (Destination: destinations[i], Candidate: item)))
            .Where(c => c.Candidate.Score >= _minimumScore)
            .OrderByDescending(c => c.Candidate.Score).ThenByDescending(c => c.Candidate.HasSameName)
            .ToList();
        Match(canCopy: false);
        if (settings.FindsCopies)
        {
            Match(canCopy: true);
        }

        void Match(bool canCopy)
        {
            foreach (var (destination, candidate) in candidates)
            {
                if (destination.Source is null && (canCopy || !candidate.Source.IsUsed))
                {
                    destination.SetSource(candidate.Source, candidate.Score);
                }
            }
        }
    }

    /// <summary>
    /// Compares the files whose name was deleted from one directory and added to another one, if it is unique on both sides. This requires
    /// a higher similarity, since what follows could find a better source.
    /// </summary>
    private void MatchSameNames(CancellationToken cancellationToken)
    {
        var minimumScore = _minimumScore + ((ContentFingerprint.MaxScore - _minimumScore) / 2);
        var sources = _sources.Where(s => !s.IsUsed).ToLookup(s => s.Name);
        var destinations = _destinations.Where(d => d.Source is null).ToLookup(d => d.Name);
        foreach (var group in sources)
        {
            if (group.Count() > 1 || destinations[group.Key].Take(2).ToList() is not [var destination])
            {
                continue;
            }

            var source = group.Single();
            if (IsRegular(source.File) && IsRegular(destination.File))
            {
                var score = ContentFingerprint.Compare(
                    Read(source.File, cancellationToken), Read(destination.File, cancellationToken), minimumScore);
                if (score >= minimumScore)
                {
                    destination.SetSource(source, score);
                }
            }
        }
    }

    /// <summary>Compares each destination with each source, and keeps the best sources of each one.</summary>
    private RenameCandidates[] FindCandidates(List<Source> sources, List<Destination> destinations, CancellationToken cancellationToken)
    {
        var results = destinations.Select(_ => new RenameCandidates()).ToArray();
        for (var start = 0; start < sources.Count;)
        {
            var held = new List<ContentFingerprint?>();
            for (var length = 0L; start + held.Count < sources.Count && length < maxHeldLength;)
            {
                var fingerprint = ReadRegular(sources[start + held.Count].File, cancellationToken);
                length += fingerprint?.Size ?? 0;
                held.Add(fingerprint);
            }

            for (var i = 0; i < destinations.Count; i++)
            {
                var content = ReadRegular(destinations[i].File, cancellationToken);
                for (var j = 0; j < held.Count; j++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var source = sources[start + j];
                    var score = content is not null && held[j] is { } other ? ContentFingerprint.Compare(other, content, _minimumScore) : 0;
                    results[i].Add(new RenameCandidate(source, score, source.Name == destinations[i].Name));
                }
            }

            start += held.Count;
        }

        return results;
    }

    /// <summary>Reads a file, or returns null for a link or a submodule: these can only be renamed without any other change.</summary>
    private ContentFingerprint? ReadRegular(GitFileVersion file, CancellationToken cancellationToken) =>
        IsRegular(file) ? Read(file, cancellationToken) : null;

    private ContentFingerprint Read(GitFileVersion file, CancellationToken cancellationToken) =>
        ContentFingerprint.Create(repository.ReadBlob(file.Id, cancellationToken).Content.Span);

    private static bool IsRegular(GitFileVersion file) => file.Mode is GitFileMode.File or GitFileMode.Executable;

    /// <summary>A file that may have been renamed or copied.</summary>
    /// <param name="file">The file.</param>
    /// <param name="isKept">Whether something still exists at its path.</param>
    internal sealed class Source(GitFileVersion file, bool isKept)
    {
        public GitFileVersion File { get; } = file;

        public GitPath Name { get; } = file.Path.GetName();

        /// <summary>The number of files that come from it, including itself if it is kept.</summary>
        public int RemainingUses { get; set; } = isKept ? 1 : 0;

        public bool IsUsed { get; set; } = isKept;
    }

    /// <summary>A new file, which may come from another one.</summary>
    private sealed class Destination(GitFileVersion file)
    {
        public GitFileVersion File { get; } = file;

        public GitPath Name { get; } = file.Path.GetName();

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
