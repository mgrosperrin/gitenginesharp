namespace GitEngineSharp.Merging;

/// <summary>One of the two versions to merge.</summary>
internal enum MergeSide
{
    Ours,
    Theirs,
}

internal static class MergeSides
{
    public static readonly MergeSide[] All = [MergeSide.Ours, MergeSide.Theirs];

    public static MergeSide GetOther(this MergeSide side) => side == MergeSide.Ours ? MergeSide.Theirs : MergeSide.Ours;
}
