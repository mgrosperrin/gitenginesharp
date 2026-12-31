namespace GitEngineSharp.Diff;

/// <summary>
/// Chooses the place of changes that could be at several ones. When a function is added after another one, for example, its
/// closing brace and the one of the previous function are interchangeable.
/// </summary>
/// <param name="oldIds">The old lines: the same number means the same content.</param>
/// <param name="newIds">The new lines.</param>
/// <param name="text">The text whose indentation guides the choice. Without it, changes are placed as low as possible.</param>
/// <remarks>
/// Removed lines and added lines move separately, the removed ones first. A block of them can move by one line towards the end if its first line
/// is the same as the line that follows it, and by one line towards the start if its last line is the same as the line that precedes it. Blocks
/// that meet become a single one, which makes fewer places to read. If a block can be next to lines that change in the other content, it goes
/// there: what replaces a line is shown with it.
/// </remarks>
internal sealed class ChangePlacer(int[] oldIds, int[] newIds, (LineSet Old, LineSet New)? text)
{
    // Random contents need about two moves per line. This limit is there for those made to need many more: past it, changes
    // stay where they are, which is still correct.
    private long _remainingMoves = 16L * ((long)oldIds.Length + newIds.Length);

    /// <summary>Places changes that are in order, and returns them in order.</summary>
    public List<GitLineChange> Place(List<GitLineChange> changes, CancellationToken cancellationToken)
    {
        var oldBlocks = new List<Block>(changes.Count);
        var newBlocks = new List<Block>(changes.Count);
        var kept = 0;
        var oldEnd = 0;
        foreach (var change in changes)
        {
            kept += change.OldStart - oldEnd;
            oldEnd = change.OldEnd;
            if (change.OldCount > 0)
            {
                oldBlocks.Add(new Block(change.OldStart, change.OldCount, kept));
            }

            if (change.NewCount > 0)
            {
                newBlocks.Add(new Block(change.NewStart, change.NewCount, kept));
            }
        }

        oldBlocks = Place(oldBlocks, oldIds, text?.Old, newBlocks, cancellationToken);
        newBlocks = Place(newBlocks, newIds, text?.New, oldBlocks, cancellationToken);
        return Combine(oldBlocks, newBlocks);
    }

    /// <summary>Places the changed lines of one of the contents.</summary>
    private List<Block> Place(List<Block> blocks, int[] ids, LineSet? lines, List<Block> otherBlocks, CancellationToken cancellationToken)
    {
        var others = otherBlocks.Select(b => b.KeptBefore).ToHashSet();
        Indentation? indentation = null;
        var placed = new List<Block>(blocks.Count);
        for (var next = 0; next < blocks.Count;)
        {
            var current = blocks[next++];
            int count;
            int highest;
            int? besideOther;
            do
            {
                count = current.Count;
                while (CanMoveUp(current))
                {
                    current = current.Move(-1);
                    if (placed.Count > 0 && placed[^1].KeptBefore == current.KeptBefore)
                    {
                        current = placed[^1].Join(current);
                        placed.RemoveAt(placed.Count - 1);
                    }
                }

                highest = current.Start;
                besideOther = others.Contains(current.KeptBefore) ? current.Start : null;
                while (CanMoveDown(current))
                {
                    current = current.Move(1);
                    if (next < blocks.Count && blocks[next].KeptBefore == current.KeptBefore)
                    {
                        current = current.Join(blocks[next++]);
                    }

                    besideOther = others.Contains(current.KeptBefore) ? current.Start : besideOther;
                }
            }
            while (current.Count != count);

            if (besideOther is { } start)
            {
                current = current.Move(start - current.Start);
            }
            else if (highest < current.Start && lines is not null)
            {
                indentation ??= new Indentation(lines, cancellationToken);
                current = current.Move(ChooseMove(current, highest, indentation, cancellationToken));
            }

            placed.Add(current);
        }

        return placed;

        bool CanMoveUp(Block block) => block.KeptBefore > 0 && AreSame(ids, block.Start - 1, block.End - 1, cancellationToken);

        bool CanMoveDown(Block block) => block.End < ids.Length && AreSame(ids, block.Start, block.End, cancellationToken);
    }

    /// <summary>Whether two lines are the same, as long as the limit of moves is not reached.</summary>
    private bool AreSame(int[] ids, int first, int second, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ids[first] == ids[second] && _remainingMoves-- > 0;
    }

    /// <summary>Returns the move whose limits are the best places to cut the text. In case of equality, the lowest place.</summary>
    private static int ChooseMove(Block block, int highest, Indentation indentation, CancellationToken cancellationToken)
    {
        var best = 0;
        var bestCost = (long.MaxValue, long.MaxValue);
        for (var move = 0; move >= highest - block.Start; move--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = indentation.GetCutCost(block.Start + move);
            var second = indentation.GetCutCost(block.End + move);
            var cost = (first.Width + second.Width, first.Style + second.Style);
            if (cost.CompareTo(bestCost) < 0)
            {
                best = move;
                bestCost = cost;
            }
        }

        return best;
    }

    /// <summary>Puts together the removed and added lines that are at the same place.</summary>
    private static List<GitLineChange> Combine(List<Block> oldBlocks, List<Block> newBlocks)
    {
        var changes = new List<GitLineChange>(Math.Max(oldBlocks.Count, newBlocks.Count));
        var (nextOld, nextNew) = (0, 0);
        var (removed, added) = (0, 0);
        while (nextOld < oldBlocks.Count || nextNew < newBlocks.Count)
        {
            var kept = Math.Min(
                nextOld < oldBlocks.Count ? oldBlocks[nextOld].KeptBefore : int.MaxValue,
                nextNew < newBlocks.Count ? newBlocks[nextNew].KeptBefore : int.MaxValue);
            var oldCount = nextOld < oldBlocks.Count && oldBlocks[nextOld].KeptBefore == kept ? oldBlocks[nextOld++].Count : 0;
            var newCount = nextNew < newBlocks.Count && newBlocks[nextNew].KeptBefore == kept ? newBlocks[nextNew++].Count : 0;
            changes.Add(new GitLineChange(kept + removed, oldCount, kept + added, newCount));
            removed += oldCount;
            added += newCount;
        }

        return changes;
    }

    /// <summary>Lines of a content that the other one does not have.</summary>
    /// <param name="Start">The first line.</param>
    /// <param name="Count">The number of lines.</param>
    /// <param name="KeptBefore">
    /// The number of lines before it that both contents have. It is the same for the blocks of the two contents that replace each other.
    /// </param>
    private readonly record struct Block(int Start, int Count, int KeptBefore)
    {
        public int End => Start + Count;

        public Block Move(int lines) => this with { Start = Start + lines, KeptBefore = KeptBefore + lines };

        public Block Join(Block next) => this with { Count = Count + next.Count };
    }
}
