namespace GitEngineSharp.Diff;

/// <summary>A file from which another one may come.</summary>
/// <param name="Source">The original file.</param>
/// <param name="Score">The similarity of the contents.</param>
/// <param name="HasSameName">Whether only the directory differs.</param>
internal readonly record struct RenameCandidate(RenameDetector.Source Source, int Score, bool HasSameName);

/// <summary>The best original files of a new one. As in Git, only four are kept, to take little memory.</summary>
internal sealed class RenameCandidates
{
    private const int MaxCount = 4;

    private readonly List<RenameCandidate> _items = new(MaxCount);

    /// <summary>The candidates, in an order that decides between equal ones. A better candidate takes the place of the one that it replaces.</summary>
    public IReadOnlyList<RenameCandidate> Items => _items;

    public void Add(RenameCandidate candidate)
    {
        if (_items.Count < MaxCount)
        {
            _items.Add(candidate);
            return;
        }

        var worst = 0;
        for (var i = 1; i < MaxCount; i++)
        {
            worst = IsBetter(_items[worst], _items[i]) ? i : worst;
        }

        if (IsBetter(candidate, _items[worst]))
        {
            _items[worst] = candidate;
        }
    }

    private static bool IsBetter(RenameCandidate left, RenameCandidate right) =>
        left.Score > right.Score || (left.Score == right.Score && left.HasSameName && !right.HasSameName);
}
