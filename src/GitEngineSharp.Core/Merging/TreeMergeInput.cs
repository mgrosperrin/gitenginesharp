namespace GitEngineSharp.Merging;

/// <summary>What to merge.</summary>
/// <param name="Base">The tree of the common ancestor, or null for an empty one.</param>
/// <param name="Ours">Our tree.</param>
/// <param name="Theirs">Their tree.</param>
/// <param name="Labels">The names of the versions.</param>
/// <param name="Depth">0 for the merge that was asked, more for the merge of its ancestors, which nobody sees.</param>
internal sealed record TreeMergeInput(ObjectId? Base, ObjectId Ours, ObjectId Theirs, MergeLabels Labels, int Depth)
{
    public ObjectId this[MergeSide side] => side == MergeSide.Ours ? Ours : Theirs;

    /// <summary>Whether the result is only a common ancestor for another merge. A conflict then gives what suits it best.</summary>
    public bool IsAncestor => Depth > 0;
}
