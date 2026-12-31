namespace GitEngineSharp.Diff;

/// <summary>How to look for renames.</summary>
/// <param name="FindsCopies">Whether a file can come from one that still exists or that was already renamed.</param>
/// <param name="MinimumSimilarity">From 1 to 100 percent.</param>
/// <param name="Limit">
/// The number of files on each side beyond which only the most obvious renames are found, or 0. By default, Git takes 1,000 to show
/// differences and 7,000 to merge.
/// </param>
/// <param name="IgnoresEmptyFiles">Whether an empty file is never renamed, as when Git merges.</param>
internal sealed record RenameSettings(bool FindsCopies, int MinimumSimilarity, int Limit, bool IgnoresEmptyFiles = false);
