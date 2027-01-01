namespace GitEngineSharp.Diff;

/// <summary>
/// Chooses the place of changes that could be at several ones. When a function is added after another one, for example, its
/// closing brace and the one of the previous function are interchangeable.
/// </summary>
/// <param name="oldIds">The old lines: the same number means the same content.</param>
/// <param name="newIds">The new lines.</param>
/// <param name="text">The text whose indentation guides the choice. Without it, changes are placed as low as possible.</param>
/// <param name="flags">
/// A flag for each possible ID, all of them false, to compare again the lines that face each other after a move. Null not to do it.
/// </param>
/// <remarks>
/// Removed lines and added lines move separately, the removed ones first. A block of them can move by one line towards the end if its first line
/// is the same as the line that follows it, and by one line towards the start if its last line is the same as the line that precedes it. Blocks
/// that meet become a single one, which makes fewer places to read. If a block can be next to lines that change in the other content, it goes
/// there: what replaces a line is shown with it. The lines that are now face to face can have some in common: since version 2.54,
/// Git compares them again after the "histogram" algorithm.
/// </remarks>
internal sealed class ChangePlacer(int[] oldIds, int[] newIds, (LineSet Old, LineSet New)? text, bool[]? flags = null)
{
    // Random contents need about two moves per line. This limit is there for those made to need many more: past it, changes
    // stay where they are, which is still correct.
    private long _remainingMoves = 16L * ((long)oldIds.Length + newIds.Length);

    /// <summary>Places changes that are in order, and returns them in order.</summary>
    public List<GitLineChange> Place(List<GitLineChange> changes, CancellationToken cancellationToken)
    {
        var (oldBlocks, newBlocks) = Separate(changes);
        oldBlocks = Place(oldBlocks, oldIds, text?.Old, newBlocks, cancellationToken);
        (oldBlocks, newBlocks) = Separate(Combine(oldBlocks, newBlocks, cancellationToken));
        newBlocks = Place(newBlocks, newIds, text?.New, oldBlocks, cancellationToken);
        return Combine(oldBlocks, newBlocks, cancellationToken);
    }

    /// <summary>Separates the removed lines from the added ones.</summary>
    private static (List<Block> Old, List<Block> New) Separate(List<GitLineChange> changes)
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

        return (oldBlocks, newBlocks);
    }

    /// <summary>Places the changed lines of one of the contents, block by block from the start.</summary>
    private List<Block> Place(List<Block> blocks, int[] ids, LineSet? lines, List<Block> otherBlocks, CancellationToken cancellationToken)
    {
        var indentation = new Lazy<Indentation?>(() => lines is null ? null : new Indentation(lines, cancellationToken));
        var placed = new Stack<Block>(blocks.Count);
        var following = new Stack<Block>(blocks.AsEnumerable().Reverse());
        while (following.TryPop(out var block))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var places = FindPlaces(block, ids, placed, following);
            if (places.MeetsPrevious)
            {
                following.Push(placed.Pop().Join(block));
            }
            else if (places.MeetsNext)
            {
                following.Push(block.Move(places.Lowest).Join(following.Pop()));
            }
            else
            {
                placed.Push(block.Move(FindBesideOther(block, places, otherBlocks) ?? ChooseCut(block, places, indentation, cancellationToken)));
            }
        }

        return [.. placed.Reverse()];
    }

    /// <summary>
    /// Finds all the places that a block can take. To move by several lines, the lines that it leaves must be the same as those that it takes:
    /// this is the number of lines that are the same from both of its limits.
    /// </summary>
    private Places FindPlaces(Block block, int[] ids, Stack<Block> placed, Stack<Block> following)
    {
        var before = placed.TryPeek(out var previous) ? block.KeptBefore - previous.KeptBefore : block.KeptBefore;
        var after = following.TryPeek(out var next) ? next.KeptBefore - block.KeptBefore : ids.Length - block.End;
        before = (int)Math.Min(before, _remainingMoves);

        var up = 0;
        while (up < before && ids[block.Start - up - 1] == ids[block.End - up - 1])
        {
            up++;
        }

        _remainingMoves -= up;
        if (placed.Count > 0 && block.KeptBefore - up == previous.KeptBefore)
        {
            return new Places(-up, 0, MeetsPrevious: true, MeetsNext: false);
        }

        after = (int)Math.Min(after, _remainingMoves);
        var down = ids.AsSpan(block.Start, after).CommonPrefixLength(ids.AsSpan(block.End, after));
        _remainingMoves -= down;
        return new Places(-up, down, MeetsPrevious: false, MeetsNext: following.Count > 0 && block.KeptBefore + down == next.KeptBefore);
    }

    /// <summary>Finds the lowest place that is next to lines that change in the other content.</summary>
    /// <returns>The move that goes there, or null if there is none.</returns>
    private static int? FindBesideOther(Block block, Places places, List<Block> otherBlocks)
    {
        // The first block that is too low.
        var (start, end) = (0, otherBlocks.Count);
        while (start < end)
        {
            var middle = (start + end) / 2;
            (start, end) = otherBlocks[middle].KeptBefore <= block.KeptBefore + places.Lowest ? (middle + 1, end) : (start, middle);
        }

        return start > 0 && otherBlocks[start - 1].KeptBefore - block.KeptBefore is var move && move >= places.Highest ? move : null;
    }

    /// <summary>Finds the move whose limits are the best places to cut the text. In case of equality, or without a text, the lowest place.</summary>
    private static int ChooseCut(Block block, Places places, Lazy<Indentation?> indentation, CancellationToken cancellationToken)
    {
        if (places.Highest == places.Lowest || indentation.Value is not { } text)
        {
            return places.Lowest;
        }

        return Enumerable.Range(places.Highest, places.Lowest - places.Highest + 1).Reverse().MinBy(move =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = text.GetCutCost(block.Start + move);
            var second = text.GetCutCost(block.End + move);
            return (first.Width + second.Width, first.Style + second.Style);
        });
    }

    /// <summary>Puts together the removed and added lines that are at the same place.</summary>
    private List<GitLineChange> Combine(List<Block> oldBlocks, List<Block> newBlocks, CancellationToken cancellationToken)
    {
        var changes = new List<GitLineChange>(Math.Max(oldBlocks.Count, newBlocks.Count));
        var (nextOld, nextNew) = (0, 0);
        var (removed, added) = (0, 0);
        while (nextOld < oldBlocks.Count || nextNew < newBlocks.Count)
        {
            var kept = Math.Min(
                nextOld < oldBlocks.Count ? oldBlocks[nextOld].KeptBefore : int.MaxValue,
                nextNew < newBlocks.Count ? newBlocks[nextNew].KeptBefore : int.MaxValue);
            var old = nextOld < oldBlocks.Count && oldBlocks[nextOld].KeptBefore == kept ? oldBlocks[nextOld++] : default;
            var @new = nextNew < newBlocks.Count && newBlocks[nextNew].KeptBefore == kept ? newBlocks[nextNew++] : default;
            var change = new GitLineChange(kept + removed, old.Count, kept + added, @new.Count);
            if (flags is not null && old.Count > 0 && @new.Count > 0 && (old.HasMoved || @new.HasMoved))
            {
                changes.AddRange(CompareAgain(change, flags, startsWithNew: @new.HasMoved, cancellationToken));
            }
            else
            {
                changes.Add(change);
            }

            removed += old.Count;
            added += @new.Count;
        }

        return changes;
    }

    /// <summary>
    /// Compares the lines of a change. As observed in Git, the content whose blocks have moved comes first: this decides between equally small
    /// results.
    /// </summary>
    private IEnumerable<GitLineChange> CompareAgain(GitLineChange change, bool[] allFlags, bool startsWithNew, CancellationToken cancellationToken)
    {
        var old = oldIds.AsSpan(change.OldStart, change.OldCount);
        var @new = newIds.AsSpan(change.NewStart, change.NewCount);
        var changes = startsWithNew
            ? LineMatcher.FindChanges(@new, old, allFlags, cancellationToken).Select(c => new GitLineChange(c.NewStart, c.NewCount, c.OldStart, c.OldCount))
            : LineMatcher.FindChanges(old, @new, allFlags, cancellationToken);
        return changes.Select(c => c with { OldStart = change.OldStart + c.OldStart, NewStart = change.NewStart + c.NewStart });
    }

    /// <summary>Lines of a content that the other one does not have.</summary>
    /// <param name="Start">The first line.</param>
    /// <param name="Count">The number of lines.</param>
    /// <param name="KeptBefore">
    /// The number of lines before it that both contents have. It is the same for the blocks of the two contents that replace each other.
    /// </param>
    /// <param name="HasMoved">Whether it is no longer at its first place, or contains several blocks that have met.</param>
    private readonly record struct Block(int Start, int Count, int KeptBefore, bool HasMoved = false)
    {
        public int End => Start + Count;

        public Block Move(int lines) => this with { Start = Start + lines, KeptBefore = KeptBefore + lines, HasMoved = HasMoved || lines != 0 };

        public Block Join(Block next) => this with { Count = Count + next.Count, HasMoved = true };
    }

    /// <summary>Where a block can go, as numbers of lines from its current place.</summary>
    /// <param name="Highest">The move to the highest place, zero or negative.</param>
    /// <param name="Lowest">The move to the lowest place, zero or positive.</param>
    /// <param name="MeetsPrevious">Whether the block touches the previous one at the highest place.</param>
    /// <param name="MeetsNext">Whether the block touches the next one at the lowest place. It is not looked for if it touches the previous one.</param>
    private readonly record struct Places(int Highest, int Lowest, bool MeetsPrevious, bool MeetsNext);
}
