namespace GitEngineSharp.Diff;

/// <summary>A file from which another one may come.</summary>
/// <param name="Source">The original file.</param>
/// <param name="Score">The similarity of the contents.</param>
/// <param name="HasSameName">Whether only the directory differs.</param>
/// <param name="Place">What decides between equal sources: the lowest place comes first.</param>
internal readonly record struct SimilarSource(RenameDetector.Source Source, int Score, bool HasSameName, int Place);

/// <summary>
/// The files from which a new one most likely comes. As observed in Git, there are only four places: if these files all become something
/// else, the new file comes from nowhere. A better file takes the place of the worst one, or of the first of the worst ones.
/// </summary>
internal sealed class BestSources
{
    private const int PlaceCount = 4;

    /// <summary>The first one to leave comes first.</summary>
    private readonly PriorityQueue<SimilarSource, (int Score, bool HasSameName, int Place)> _sources = new(PlaceCount);

    /// <summary>The sources, in no particular order.</summary>
    public IEnumerable<SimilarSource> Items => _sources.UnorderedItems.Select(i => i.Element);

    /// <summary>Offers a file. Those that are not similar count too, since they can take a place first.</summary>
    public void Add(RenameDetector.Source source, int score, bool hasSameName)
    {
        var place = _sources.Count;
        if (place == PlaceCount)
        {
            var worst = _sources.Peek();
            if ((score, hasSameName).CompareTo((worst.Score, worst.HasSameName)) <= 0)
            {
                return;
            }

            place = _sources.Dequeue().Place;
        }

        _sources.Enqueue(new SimilarSource(source, score, hasSameName, place), (score, hasSameName, place));
    }
}
