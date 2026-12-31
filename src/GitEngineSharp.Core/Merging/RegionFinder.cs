namespace GitEngineSharp.Merging;

/// <summary>Brings together the changes of both sides.</summary>
internal static class RegionFinder
{
    /// <summary>
    /// Returns the regions that a side changed, in order. Those that both sides changed in the same way are left out.
    /// At least one line that nobody changed separates two regions.
    /// </summary>
    /// <remarks>
    /// This is the principle of diff3, as studied in "A Formal Investigation of Diff3" (Khanna, Kunal and Pierce, 2007): what
    /// both sides kept from the common ancestor is stable, and the rest is between two stable parts. As Git does, changes that
    /// touch each other without a stable line between them are in the same region.
    /// </remarks>
    public static List<MergeRegion> Find(
        MergeInput input,
        IReadOnlyList<GitLineChange> ourChanges,
        IReadOnlyList<GitLineChange> theirChanges,
        CancellationToken cancellationToken)
    {
        // Our version can still differ from the common ancestor by what the options ignore. Git then takes theirs as it is.
        if (ourChanges.Count == 0)
        {
            return
            [
                new MergeRegion(
                    MergeRegionKind.Theirs,
                    new LineRange(0, input.Base.Count),
                    new LineRange(0, input.Ours.Count),
                    new LineRange(0, input.Theirs.Count)),
            ];
        }

        var regions = new List<MergeRegion>();
        var ours = new Side(ourChanges);
        var theirs = new Side(theirChanges);
        while (Math.Min(ours.NextStart, theirs.NextStart) is var start && start < int.MaxValue)
        {
            var (ourStart, theirStart) = (start + ours.Shift, start + theirs.Shift);
            var (isOurs, isTheirs) = (false, false);
            var end = start;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ours.NextStart <= end)
                {
                    isOurs = true;
                    end = Math.Max(end, ours.MoveNext());
                }
                else if (theirs.NextStart <= end)
                {
                    isTheirs = true;
                    end = Math.Max(end, theirs.MoveNext());
                }
                else
                {
                    break;
                }
            }

            var region = new MergeRegion(
                !isTheirs ? MergeRegionKind.Ours : !isOurs ? MergeRegionKind.Theirs : MergeRegionKind.Conflict,
                new LineRange(start, end),
                new LineRange(ourStart, end + ours.Shift),
                new LineRange(theirStart, end + theirs.Shift));
            if (region.Kind != MergeRegionKind.Conflict || !HaveSameResult(input, region, cancellationToken))
            {
                regions.Add(region);
            }
        }

        return regions;
    }

    private static bool HaveSameResult(MergeInput input, MergeRegion region, CancellationToken cancellationToken)
    {
        if (region.Ours.Count != region.Theirs.Count)
        {
            return false;
        }

        for (var i = 0; i < region.Ours.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!input.AreSame(region.Ours.Start + i, region.Theirs.Start + i))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The changes of a side, read one after the other.</summary>
    private sealed class Side(IReadOnlyList<GitLineChange> changes)
    {
        private int _next;

        /// <summary>What to add to the number of a line of the common ancestor to get the one of the same line in this side.</summary>
        public int Shift { get; private set; }

        /// <summary>Where the next change starts in the common ancestor.</summary>
        public int NextStart => _next < changes.Count ? changes[_next].OldStart : int.MaxValue;

        /// <summary>Goes past the next change, and returns where it ends in the common ancestor.</summary>
        public int MoveNext()
        {
            var change = changes[_next++];
            Shift += change.NewCount - change.OldCount;
            return change.OldEnd;
        }
    }
}
