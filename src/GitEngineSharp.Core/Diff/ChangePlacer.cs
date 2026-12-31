namespace GitEngineSharp.Diff;

/// <summary>
/// Chooses the place of changes that could be at several ones. When a function is added after another one, for example, its
/// closing brace and the one of the previous function are interchangeable.
/// </summary>
/// <param name="oldIds">The old lines: the same number means the same content.</param>
/// <param name="newIds">The new lines.</param>
/// <param name="text">The text whose indentation guides the choice. Without it, changes are placed as low as possible.</param>
/// <remarks>
/// Only a change that just adds or just removes lines can move: by one line towards the end if its first line is the same as
/// the line that follows it, and by one line towards the start if its last line is the same as the line that precedes it.
/// Changes that meet become a single one, which makes fewer places to read.
/// </remarks>
internal sealed class ChangePlacer(int[] oldIds, int[] newIds, (LineSet Old, LineSet New)? text)
{
    // Random contents need less than one move per line. This limit is there for those made to need many more: past it, changes
    // stay where they are, which is still correct.
    private long _remainingMoves = 16L * ((long)oldIds.Length + newIds.Length);

    // Computed only if a change can move.
    private Indentation? _oldIndentation;
    private Indentation? _newIndentation;

    /// <summary>Places changes that are in order, and returns them in order.</summary>
    public List<GitLineChange> Place(List<GitLineChange> changes, CancellationToken cancellationToken)
    {
        var placed = new List<GitLineChange>(changes.Count);
        var next = 0;
        while (next < changes.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = changes[next++];
            int highest;
            while (true)
            {
                // The lowest place comes first: if both neighbors can be reached, the change joins the next one.
                current = Move(current, CountMovesDown(current, next < changes.Count ? changes[next].OldStart : oldIds.Length, cancellationToken));
                if (next < changes.Count && changes[next].OldStart == current.OldEnd)
                {
                    current = Join(current, changes[next++]);
                    continue;
                }

                highest = -CountMovesUp(current, placed.Count > 0 ? placed[^1].OldEnd : 0, cancellationToken);
                if (placed.Count > 0 && placed[^1].OldEnd == current.OldStart + highest)
                {
                    current = Join(placed[^1], Move(current, highest));
                    placed.RemoveAt(placed.Count - 1);
                    continue;
                }

                break;
            }

            placed.Add(highest == 0 || text is null ? current : Move(current, ChooseMove(current, highest, text.Value, cancellationToken)));
        }

        return placed;
    }

    private static GitLineChange Move(GitLineChange change, int lines) =>
        change with { OldStart = change.OldStart + lines, NewStart = change.NewStart + lines };

    private static GitLineChange Join(GitLineChange first, GitLineChange second) =>
        new(first.OldStart, first.OldCount + second.OldCount, first.NewStart, first.NewCount + second.NewCount);

    /// <summary>Returns the lines that a change adds or removes, or nothing if it does both.</summary>
    private (int[]? Ids, int Start, int End) GetMovable(GitLineChange change) => change switch
    {
        { OldCount: 0 } => (newIds, change.NewStart, change.NewEnd),
        { NewCount: 0 } => (oldIds, change.OldStart, change.OldEnd),
        _ => default,
    };

    /// <param name="change">The change.</param>
    /// <param name="oldLimit">The old line that the change must not go past.</param>
    /// <param name="cancellationToken">Stops the count.</param>
    private int CountMovesDown(GitLineChange change, int oldLimit, CancellationToken cancellationToken)
    {
        var (ids, start, end) = GetMovable(change);
        var count = 0;
        while (ids is not null && change.OldEnd + count < oldLimit && ids[start + count] == ids[end + count] && _remainingMoves-- > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            count++;
        }

        return count;
    }

    private int CountMovesUp(GitLineChange change, int oldLimit, CancellationToken cancellationToken)
    {
        var (ids, start, end) = GetMovable(change);
        var count = 0;
        while (ids is not null && change.OldStart - count > oldLimit && ids[start - count - 1] == ids[end - count - 1] && _remainingMoves-- > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            count++;
        }

        return count;
    }

    /// <summary>Returns the move whose limits are the best places to cut the text. In case of equality, the lowest place.</summary>
    private int ChooseMove(
        GitLineChange change, int highest, (LineSet Old, LineSet New) text, CancellationToken cancellationToken)
    {
        var (_, start, end) = GetMovable(change);
        var indentation = change.OldCount == 0
            ? _newIndentation ??= new Indentation(text.New, cancellationToken)
            : _oldIndentation ??= new Indentation(text.Old, cancellationToken);
        var best = 0;
        var bestCost = (long.MaxValue, long.MaxValue);
        for (var move = 0; move >= highest; move--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = indentation.GetCutCost(start + move);
            var second = indentation.GetCutCost(end + move);
            var cost = (first.Width + second.Width, first.Style + second.Style);
            if (cost.CompareTo(bestCost) < 0)
            {
                best = move;
                bestCost = cost;
            }
        }

        return best;
    }
}
