using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>What a checkout will do. Computing it changes nothing, and finds all that can be refused.</summary>
/// <param name="Index">The index after the checkout.</param>
internal sealed record CheckoutPlan(StagingIndex Index)
{
    /// <summary>The tracked files to delete.</summary>
    public List<IndexEntry> Removed { get; } = [];

    /// <summary>The files to write.</summary>
    public List<IndexEntry> Written { get; } = [];

    /// <summary>
    /// What can be deleted to make room for the files to write, and whether it is a directory. Null if everything can be: the application has
    /// asked to lose the changes.
    /// </summary>
    public Dictionary<GitPath, bool>? Replaceable { get; init; }

    /// <summary>Gives the content of the files to write.</summary>
    public CheckoutContents? Contents { get; set; }
}
