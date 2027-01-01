namespace GitEngineSharp.Diff;

/// <summary>
/// Finds which lines two contents have in common, in the same order, with the algorithm that Eugene W. Myers published in
/// "An O(ND) Difference Algorithm and Its Variations" (Algorithmica, 1986), in its version that uses linear space.
/// </summary>
/// <remarks>
/// <para>
/// The contents are seen as a grid, whose columns are the old lines and whose rows are the new lines. A step to the right
/// removes a line, a step down adds one, and a diagonal step, which is free, keeps a line that they have in common. The
/// search advances from both corners of the grid at once, one edit further at each round, until the two sides meet.
/// The point where they meet cuts the grid into two smaller ones.
/// </para>
/// <para>
/// The time is the number of lines multiplied by the number of edits: it would explode on two large contents with little in
/// common. Two measures prevent it. First, a line that is in one content only cannot be kept, so it is left out of the grid.
/// Second, a search gives up after a number of rounds R, and cuts the grid at the point that it reached furthest from its
/// corner. No diagonal has gone further than the distance P to this point, so the search has cost at most 4 R × P steps, and the
/// part of the grid that it solves has a side of P. The total is therefore at most in the order of R × the number of lines.
/// R decreases when the number of lines increases, down to a floor from which the time is just linear.
/// </para>
/// </remarks>
internal sealed class LineMatcher
{
    // The result is the smallest possible one when the contents have few enough differences for these limits.
    private const int MaxRounds = 1024;
    private const int MinRounds = 64;
    private const long TargetSteps = 1L << 29;

    // Points of the grid that no path has reached. Far from the limits of int, since one is added to them.
    private const int UnreachedForward = -1 << 30;
    private const int UnreachedBackward = 1 << 30;

    private readonly int[] _old;
    private readonly int[] _new;
    private readonly int[] _oldPositions;
    private readonly int[] _newPositions;
    private readonly int _maxRounds;

    // The column reached on each diagonal, from each corner. The diagonal of the corner is in the middle.
    private readonly int[] _forward;
    private readonly int[] _backward;

    private readonly List<GitLineChange> _changes = [];
    private int _oldDone;
    private int _newDone;

    private LineMatcher((int[] Ids, int[] Positions) old, (int[] Ids, int[] Positions) @new)
    {
        (_old, _oldPositions) = old;
        (_new, _newPositions) = @new;
        var length = Math.Max(1, _old.Length + _new.Length);
        _maxRounds = (int)Math.Min(length, Math.Clamp(TargetSteps / length, MinRounds, MaxRounds));
        _forward = new int[(2 * _maxRounds) + 3];
        _backward = new int[(2 * _maxRounds) + 3];
    }

    /// <summary>Returns the changes in order. At least one common line separates two of them.</summary>
    /// <param name="oldIds">The old lines: the same number means the same content.</param>
    /// <param name="newIds">The new lines.</param>
    /// <param name="flags">A flag for each possible ID, all of them false. They are false again at the end, so that they can be used for other searches.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static List<GitLineChange> FindChanges(
        ReadOnlySpan<int> oldIds, ReadOnlySpan<int> newIds, bool[] flags, CancellationToken cancellationToken)
    {
        var matcher = new LineMatcher(KeepShared(oldIds, newIds, flags), KeepShared(newIds, oldIds, flags));
        matcher.Run(cancellationToken);
        matcher.AddChangeBefore(oldIds.Length, newIds.Length);
        return matcher._changes;
    }

    /// <summary>Returns the lines that the other content also has, with their position.</summary>
    private static (int[] Ids, int[] Positions) KeepShared(ReadOnlySpan<int> ids, ReadOnlySpan<int> otherIds, bool[] isShared)
    {
        foreach (var id in otherIds)
        {
            isShared[id] = true;
        }

        var count = 0;
        foreach (var id in ids)
        {
            count += isShared[id] ? 1 : 0;
        }

        var shared = new int[count];
        var positions = new int[count];
        for (int i = 0, next = 0; i < ids.Length; i++)
        {
            if (isShared[ids[i]])
            {
                shared[next] = ids[i];
                positions[next++] = i;
            }
        }

        foreach (var id in otherIds)
        {
            isShared[id] = false;
        }

        return (shared, positions);
    }

    /// <summary>Solves the grid piece by piece, from its start to its end, without recursion.</summary>
    private void Run(CancellationToken cancellationToken)
    {
        var pending = new Stack<Grid>();
        pending.Push(new Grid(0, _old.Length, 0, _new.Length));
        while (pending.TryPop(out var grid))
        {
            var (left, right, top, bottom) = grid;
            var prefix = _old.AsSpan(left..right).CommonPrefixLength(_new.AsSpan(top..bottom));
            KeepLines(left, top, prefix);
            left += prefix;
            top += prefix;

            // What is common to both ends is kept after the rest is solved. It comes back as a grid of its own.
            var suffix = 0;
            while (right > left && bottom > top && _old[right - 1] == _new[bottom - 1])
            {
                right--;
                bottom--;
                suffix++;
            }

            if (suffix > 0)
            {
                pending.Push(new Grid(right, right + suffix, bottom, bottom + suffix));
            }

            if (left < right && top < bottom)
            {
                var (x, y) = FindCut(new Grid(left, right, top, bottom), cancellationToken);
                pending.Push(new Grid(x, right, y, bottom));
                pending.Push(new Grid(left, x, top, y));
            }
        }
    }

    /// <summary>
    /// Returns a point where to cut a grid whose first lines differ, and whose last lines differ. It is on a shortest path,
    /// unless the search gave up. It is never a corner.
    /// </summary>
    private (int X, int Y) FindCut(Grid grid, CancellationToken cancellationToken)
    {
        var (left, right, top, bottom) = grid;
        var width = right - left;
        var height = bottom - top;
        var old = _old.AsSpan(left, width);
        var @new = _new.AsSpan(top, height);

        // A diagonal is the difference between the column and the row. The end corner is on the diagonal "offset".
        var offset = width - height;
        var isOffsetOdd = int.IsOddInteger(offset);
        var middle = _maxRounds + 1;
        _forward[middle] = 0;
        _backward[middle] = width;

        for (var round = 1; ; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _forward[middle - round - 1] = _forward[middle + round + 1] = UnreachedForward;
            _forward[middle - round] = _forward[middle + round] = UnreachedForward;
            for (var diagonal = LastDiagonal(round, width); diagonal >= -round && diagonal >= -height; diagonal -= 2)
            {
                var fromAbove = _forward[middle + diagonal + 1];
                var fromLeft = _forward[middle + diagonal - 1] + 1;
                var x = Math.Max(
                    fromAbove - diagonal <= height ? fromAbove : UnreachedForward,
                    fromLeft <= width ? fromLeft : UnreachedForward);
                if (x >= 0)
                {
                    while (x < width && x - diagonal < height && old[x] == @new[x - diagonal])
                    {
                        x++;
                    }

                    if (isOffsetOdd && Math.Abs(diagonal - offset) < round && x >= _backward[middle + diagonal - offset])
                    {
                        return (left + x, top + x - diagonal);
                    }
                }

                _forward[middle + diagonal] = x;
            }

            // Same thing from the end corner. Diagonals are counted from the one of this corner.
            _backward[middle - round - 1] = _backward[middle + round + 1] = UnreachedBackward;
            _backward[middle - round] = _backward[middle + round] = UnreachedBackward;
            for (var diagonal = LastDiagonal(round, height); diagonal >= -round && diagonal >= -width; diagonal -= 2)
            {
                var fromBelow = _backward[middle + diagonal - 1];
                var fromRight = _backward[middle + diagonal + 1] - 1;
                var x = Math.Min(
                    fromBelow - diagonal - offset >= 0 ? fromBelow : UnreachedBackward,
                    fromRight >= 0 ? fromRight : UnreachedBackward);
                if (x <= width)
                {
                    while (x > 0 && x - diagonal - offset > 0 && old[x - 1] == @new[x - diagonal - offset - 1])
                    {
                        x--;
                    }

                    if (!isOffsetOdd && Math.Abs(diagonal + offset) <= round && x <= _forward[middle + diagonal + offset])
                    {
                        return (left + x, top + x - diagonal - offset);
                    }
                }

                _backward[middle + diagonal] = x;
            }

            if (round == _maxRounds)
            {
                var (x, y) = FindFurthest(width, height);
                return (left + x, top + y);
            }
        }
    }

    /// <summary>The highest diagonal of a round that is inside the grid. Rounds visit one diagonal out of two.</summary>
    private static int LastDiagonal(int round, int size) => round <= size ? round : size - ((round - size) & 1);

    /// <summary>Returns the point that is the furthest from its corner, once the last round is over.</summary>
    private (int X, int Y) FindFurthest(int width, int height)
    {
        var best = (X: 0, Y: 0);
        var bestDistance = 0;
        for (var diagonal = -_maxRounds; diagonal <= _maxRounds; diagonal += 2)
        {
            var x = _forward[_maxRounds + 1 + diagonal];
            if (x >= 0 && (2 * x) - diagonal > bestDistance)
            {
                best = (x, x - diagonal);
                bestDistance = (2 * x) - diagonal;
            }

            x = _backward[_maxRounds + 1 + diagonal];
            var y = x - diagonal - (width - height);
            if (x <= width && width - x + height - y > bestDistance)
            {
                best = (x, y);
                bestDistance = width - x + height - y;
            }
        }

        return best;
    }

    private void KeepLines(int x, int y, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var oldPosition = _oldPositions[x + i];
            var newPosition = _newPositions[y + i];
            AddChangeBefore(oldPosition, newPosition);
            _oldDone = oldPosition + 1;
            _newDone = newPosition + 1;
        }
    }

    /// <summary>Adds the change between the last kept line and the next one, if there is something between them.</summary>
    private void AddChangeBefore(int oldPosition, int newPosition)
    {
        if (oldPosition > _oldDone || newPosition > _newDone)
        {
            _changes.Add(new GitLineChange(_oldDone, oldPosition - _oldDone, _newDone, newPosition - _newDone));
        }
    }

    /// <summary>A part of the grid. The right and the bottom are excluded.</summary>
    private readonly record struct Grid(int Left, int Right, int Top, int Bottom);
}
