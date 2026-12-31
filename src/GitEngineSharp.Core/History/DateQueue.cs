namespace GitEngineSharp.History;

/// <summary>Gives the most recent item first. Items with the same date come out in the order in which they were added, as in Git.</summary>
internal sealed class DateQueue<T>
{
    private readonly PriorityQueue<T, (long Date, long Rank)> _queue = new(Comparer<(long Date, long Rank)>.Create(
        (x, y) => x.Date != y.Date ? y.Date.CompareTo(x.Date) : x.Rank.CompareTo(y.Rank)));

    private long _rank;

    public int Count => _queue.Count;

    /// <summary>The date of the next item. There must be one.</summary>
    public long NextDate => _queue.TryPeek(out _, out var priority) ? priority.Date : throw new InvalidOperationException("The queue is empty.");

    public void Add(T item, long date) => _queue.Enqueue(item, (date, _rank++));

    public bool TryTake(out T item) => _queue.TryDequeue(out item!, out _);
}
