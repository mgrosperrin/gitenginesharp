namespace GitEngineSharp.Merging;

/// <summary>Lines that at least one side changed, in the three contents.</summary>
internal readonly record struct MergeRegion(MergeRegionKind Kind, LineRange Base, LineRange Ours, LineRange Theirs);
