namespace GitEngineSharp.Merging;

/// <summary>The names of the merged versions, for conflict markers and messages.</summary>
internal sealed record MergeLabels(string Base, string Ours, string Theirs)
{
    public string this[MergeSide side] => side == MergeSide.Ours ? Ours : Theirs;
}
