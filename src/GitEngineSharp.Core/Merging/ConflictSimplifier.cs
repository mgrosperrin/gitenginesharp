namespace GitEngineSharp.Merging;

/// <summary>Reduces what a person has to read to solve conflicts.</summary>
/// <remarks>The rules come from the observation of what "git merge-file" writes.</remarks>
internal static class ConflictSimplifier
{
    // Up to this number of lines, going through a conflict once is easier than through two.
    private const int MaxLinesInsideConflict = 3;

    /// <summary>
    /// Leaves out of conflicts the lines that both versions have in common, which can cut a conflict into several ones.
    /// Conflicts with little between them are then joined.
    /// </summary>
    public static List<MergeRegion> Simplify(MergeInput input, List<MergeRegion> regions, CancellationToken cancellationToken)
    {
        var simplified = new List<MergeRegion>(regions.Count);
        foreach (var region in regions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (region.Kind != MergeRegionKind.Conflict)
            {
                simplified.Add(region);
                continue;
            }

            var differences = GitTextDiff.Compare(
                input.Ours.GetContent(region.Ours.Start, region.Ours.End),
                input.Theirs.GetContent(region.Theirs.Start, region.Theirs.End),
                input.Whitespace,
                useIndentation: false,
                input.Algorithm,
                cancellationToken).Changes;
            foreach (var difference in differences)
            {
                var conflict = region with
                {
                    Ours = new LineRange(region.Ours.Start + difference.OldStart, region.Ours.Start + difference.OldEnd),
                    Theirs = new LineRange(region.Theirs.Start + difference.NewStart, region.Theirs.Start + difference.NewEnd),
                };

                // Regions follow each other: if both are conflicts, the versions have the same lines between them.
                if (simplified is [.., { Kind: MergeRegionKind.Conflict } last]
                    && !IsWorthSeparating(input, last.Ours.End, conflict.Ours.Start, cancellationToken))
                {
                    simplified[^1] = new MergeRegion(
                        MergeRegionKind.Conflict,
                        new LineRange(last.Base.Start, conflict.Base.End),
                        new LineRange(last.Ours.Start, conflict.Ours.End),
                        new LineRange(last.Theirs.Start, conflict.Theirs.End));
                }
                else
                {
                    simplified.Add(conflict);
                }
            }
        }

        return simplified;
    }

    /// <summary>Leaves out of conflicts the lines that both versions have in common at the start and at the end.</summary>
    public static List<MergeRegion> Trim(MergeInput input, List<MergeRegion> regions, CancellationToken cancellationToken) =>
        regions.ConvertAll(region => region.Kind == MergeRegionKind.Conflict ? Trim(input, region, cancellationToken) : region);

    private static MergeRegion Trim(MergeInput input, MergeRegion region, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (ourStart, ourEnd) = region.Ours;
        var (theirStart, theirEnd) = region.Theirs;
        while (ourStart < ourEnd && theirStart < theirEnd && input.AreSame(ourStart, theirStart))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ourStart++;
            theirStart++;
        }

        while (ourStart < ourEnd && theirStart < theirEnd && input.AreSame(ourEnd - 1, theirEnd - 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ourEnd--;
            theirEnd--;
        }

        return region with { Ours = new LineRange(ourStart, ourEnd), Theirs = new LineRange(theirStart, theirEnd) };
    }

    /// <summary>
    /// Whether there is enough between two conflicts to keep them apart: a few lines, of which one has a letter or a digit.
    /// Lines with only braces, for example, say nothing.
    /// </summary>
    private static bool IsWorthSeparating(MergeInput input, int start, int end, CancellationToken cancellationToken)
    {
        if (end - start <= MaxLinesInsideConflict)
        {
            return false;
        }

        for (var i = start; i < end; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var value in input.Ours[i].Span)
            {
                if (char.IsAsciiLetterOrDigit((char)value))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
