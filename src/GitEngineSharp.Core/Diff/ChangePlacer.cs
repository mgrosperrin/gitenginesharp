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
    // Limits that keep the time to examine a place constant.
    private const int MaxBlankLines = 20;
    private const int MaxIndentation = 200;
    private const int TabWidth = 8;

    // Random contents need less than one move per line. This limit is there for those made to need many more: past it, changes
    // stay where they are, which is still correct.
    private long _remainingMoves = 16L * ((long)oldIds.Length + newIds.Length);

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
                current = Move(current, CountMovesDown(current, next < changes.Count ? changes[next].OldStart : oldIds.Length));
                if (next < changes.Count && changes[next].OldStart == current.OldEnd)
                {
                    current = Join(current, changes[next++]);
                    continue;
                }

                highest = -CountMovesUp(current, placed.Count > 0 ? placed[^1].OldEnd : 0);
                if (placed.Count > 0 && placed[^1].OldEnd == current.OldStart + highest)
                {
                    current = Join(placed[^1], Move(current, highest));
                    placed.RemoveAt(placed.Count - 1);
                    continue;
                }

                break;
            }

            placed.Add(highest == 0 || text is null ? current : Move(current, ChooseMove(current, highest, text.Value)));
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
    private int CountMovesDown(GitLineChange change, int oldLimit)
    {
        var (ids, start, end) = GetMovable(change);
        var count = 0;
        while (ids is not null && change.OldEnd + count < oldLimit && ids[start + count] == ids[end + count] && _remainingMoves-- > 0)
        {
            count++;
        }

        return count;
    }

    private int CountMovesUp(GitLineChange change, int oldLimit)
    {
        var (ids, start, end) = GetMovable(change);
        var count = 0;
        while (ids is not null && change.OldStart - count > oldLimit && ids[start - count - 1] == ids[end - count - 1] && _remainingMoves-- > 0)
        {
            count++;
        }

        return count;
    }

    /// <summary>Returns the move whose limits are the best places to cut the text. In case of equality, the lowest place.</summary>
    private static int ChooseMove(GitLineChange change, int highest, (LineSet Old, LineSet New) text)
    {
        var (lines, start, end) = change.OldCount == 0
            ? (text.New, change.NewStart, change.NewEnd)
            : (text.Old, change.OldStart, change.OldEnd);
        var best = 0;
        var bestCost = int.MaxValue;
        for (var move = 0; move >= highest; move--)
        {
            var cost = GetCutCost(lines, start + move) + GetCutCost(lines, end + move);
            if (cost < bestCost)
            {
                best = move;
                bestCost = cost;
            }
        }

        return best;
    }

    /// <summary>
    /// Tells how much a cut before a line breaks the structure of the text. The less indented the line, the better the cut.
    /// Then comes a cut after blank lines, then one that enters a block, and last one that leaves a block.
    /// </summary>
    /// <remarks>These rules come from the observation of what Git does with changes in source code.</remarks>
    private static int GetCutCost(LineSet lines, int index)
    {
        // Blank lines have the indentation of the line that follows them.
        var next = index;
        while (next < lines.Count && next < index + MaxBlankLines && GetIndentation(lines[next].Span) is null)
        {
            next++;
        }

        var previous = index - 1;
        while (previous >= 0 && previous >= index - MaxBlankLines && GetIndentation(lines[previous].Span) is null)
        {
            previous--;
        }

        var indentation = next < lines.Count ? GetIndentation(lines[next].Span) ?? 0 : 0;
        var previousIndentation = previous >= 0 ? GetIndentation(lines[previous].Span) ?? 0 : 0;
        var blankLines = index - 1 - previous;
        return (1000 * indentation) - (4 * blankLines) + Math.Sign(previousIndentation - indentation) switch
        {
            > 0 => 2,
            < 0 => -1,
            _ => 0,
        };
    }

    /// <summary>Returns the width of the whitespace that starts a line, or null if there is nothing else in the line.</summary>
    private static int? GetIndentation(ReadOnlySpan<byte> line)
    {
        var width = 0;
        foreach (var value in line)
        {
            if (!Whitespace.IsWhitespace(value))
            {
                return width;
            }

            width = value == '\t' ? width + TabWidth - (width % TabWidth) : width + 1;
            if (width >= MaxIndentation)
            {
                return MaxIndentation;
            }
        }

        return null;
    }
}
