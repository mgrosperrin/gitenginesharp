namespace GitEngineSharp.Merging;

/// <summary>Who changed a region.</summary>
internal enum MergeRegionKind
{
    /// <summary>Only our side.</summary>
    Ours,

    /// <summary>Only the other side.</summary>
    Theirs,

    /// <summary>Both sides, in different ways.</summary>
    Conflict,
}
