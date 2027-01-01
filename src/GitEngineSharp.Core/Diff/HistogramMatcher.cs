namespace GitEngineSharp.Diff;

/// <summary>
/// Finds which lines two contents have in common with the "histogram" algorithm, that Shawn O. Pearce designed for JGit from the "patience"
/// one of Bram Cohen.
/// </summary>
/// <remarks>
/// <para>
/// The block of common lines that contains the rarest line of the old content is kept, or the longest one between equals. What comes before and
/// after is then handled in the same way. A part whose common lines are all repeated many times is left to <see cref="LineMatcher"/>.
/// </para>
/// <para>
/// Each block can require reading everything that is left. This is only a problem for contents made for it: past a limit on the total work,
/// <see cref="LineMatcher"/> handles the rest.
/// </para>
/// </remarks>
internal sealed class HistogramMatcher
{
    /// <summary>A line that is repeated more than this in a part of the old content cannot be the start of a block.</summary>
    private const int MaxOccurrences = 64;

    private const long MinSteps = 1L << 24;
    private const int StepsPerLine = 1024;

    private readonly int[] _old;
    private readonly int[] _new;
    private readonly bool[] _flags;

    // For the part being handled: the first place of each line in the old content, and how many times it is there.
    private readonly int[] _first;
    private readonly int[] _counts;

    // The next place of the same line.
    private readonly int[] _following;
    private readonly List<GitLineChange> _changes = [];
    private long _remainingSteps;

    private HistogramMatcher(int[] oldIds, int[] newIds, bool[] flags)
    {
        _old = oldIds;
        _new = newIds;
        _flags = flags;
        _first = new int[flags.Length];
        _counts = new int[flags.Length];
        _following = new int[oldIds.Length];
        _remainingSteps = Math.Max(MinSteps, StepsPerLine * ((long)oldIds.Length + newIds.Length));
    }

    /// <summary>Returns the changes in order. At least one common line separates two of them.</summary>
    /// <param name="oldIds">The old lines: the same number means the same content.</param>
    /// <param name="newIds">The new lines.</param>
    /// <param name="flags">A flag for each possible ID, all of them false. They are false again at the end, so that they can be used for other searches.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static List<GitLineChange> FindChanges(int[] oldIds, int[] newIds, bool[] flags, CancellationToken cancellationToken)
    {
        var matcher = new HistogramMatcher(oldIds, newIds, flags);
        matcher.Run(cancellationToken);
        return matcher._changes;
    }

    private void Run(CancellationToken cancellationToken)
    {
        // From the start to the end, without recursion: the number of blocks depends on the contents.
        var pending = new Stack<GitLineChange>();
        pending.Push(new GitLineChange(0, _old.Length, 0, _new.Length));
        while (pending.TryPop(out var part))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (part.OldCount == 0 || part.NewCount == 0)
            {
                Add(part);
                continue;
            }

            var (block, hasCommonLine) = _remainingSteps > 0 ? FindBlock(part, cancellationToken) : (null, true);
            if (block is { } found)
            {
                pending.Push(new GitLineChange(found.OldEnd, part.OldEnd - found.OldEnd, found.NewEnd, part.NewEnd - found.NewEnd));
                pending.Push(new GitLineChange(part.OldStart, found.OldStart - part.OldStart, part.NewStart, found.NewStart - part.NewStart));
            }
            else if (hasCommonLine)
            {
                AddShortestChanges(part, cancellationToken);
            }
            else
            {
                Add(part);
            }
        }
    }

    /// <summary>Finds the lines to keep in a part. Also tells whether there are common lines, even if they are too frequent.</summary>
    private (GitLineChange? Block, bool HasCommonLine) FindBlock(GitLineChange part, CancellationToken cancellationToken)
    {
        CountLines(part);
        GitLineChange? best = null;
        var bestCount = MaxOccurrences;
        var hasCommonLine = false;
        for (var start = part.NewStart; start < part.NewEnd;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = _counts[_new[start]];
            var next = start + 1;
            hasCommonLine |= count > 0;
            if (count > 0 && count <= bestCount)
            {
                for (var place = _first[_new[start]]; place >= 0;)
                {
                    var (block, rarest) = Extend(part, place, start);
                    next = Math.Max(next, block.NewEnd);
                    if (rarest < bestCount || best is null || block.OldCount > best.Value.OldCount)
                    {
                        (best, bestCount) = (block, rarest);
                    }

                    do
                    {
                        place = _following[place];
                        _remainingSteps--;
                    }
                    while (place >= 0 && place < block.OldEnd);
                }
            }

            _remainingSteps--;
            start = next;
        }

        ForgetLines(part);
        return (best, hasCommonLine);
    }

    /// <summary>Extends a common line to those around it. Also returns the number of occurrences of the rarest one.</summary>
    private (GitLineChange Block, int Rarest) Extend(GitLineChange part, int oldLine, int newLine)
    {
        var rarest = _counts[_old[oldLine]];
        var before = 0;
        while (oldLine - before > part.OldStart && newLine - before > part.NewStart && _old[oldLine - before - 1] == _new[newLine - before - 1])
        {
            before++;
            rarest = Math.Min(rarest, _counts[_old[oldLine - before]]);
        }

        var after = 1;
        while (oldLine + after < part.OldEnd && newLine + after < part.NewEnd && _old[oldLine + after] == _new[newLine + after])
        {
            rarest = Math.Min(rarest, _counts[_old[oldLine + after]]);
            after++;
        }

        _remainingSteps -= before + after;
        return (new GitLineChange(oldLine - before, before + after, newLine - before, before + after), rarest);
    }

    private void CountLines(GitLineChange part)
    {
        for (var i = part.OldEnd - 1; i >= part.OldStart; i--)
        {
            var id = _old[i];
            _following[i] = _counts[id]++ == 0 ? -1 : _first[id];
            _first[id] = i;
        }

        _remainingSteps -= part.OldCount;
    }

    private void ForgetLines(GitLineChange part)
    {
        foreach (var id in _old.AsSpan(part.OldStart, part.OldCount))
        {
            _counts[id] = 0;
        }
    }

    private void AddShortestChanges(GitLineChange part, CancellationToken cancellationToken)
    {
        var changes = LineMatcher.FindChanges(
            _old.AsSpan(part.OldStart, part.OldCount), _new.AsSpan(part.NewStart, part.NewCount), _flags, cancellationToken);
        foreach (var change in changes)
        {
            Add(change with { OldStart = part.OldStart + change.OldStart, NewStart = part.NewStart + change.NewStart });
        }
    }

    private void Add(GitLineChange change)
    {
        if (change.OldCount > 0 || change.NewCount > 0)
        {
            _changes.Add(change);
        }
    }
}
