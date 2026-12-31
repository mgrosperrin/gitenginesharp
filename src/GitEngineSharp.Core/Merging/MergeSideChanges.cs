namespace GitEngineSharp.Merging;

/// <summary>What one side of a merge has changed since the merge base.</summary>
/// <param name="Changes">The changes, with the renames.</param>
/// <param name="RemovedDirectories">The directories of the merge base that no longer exist on this side.</param>
/// <param name="AddedPaths">
/// The files whose path exists neither in the merge base nor on the other side. This includes the new paths of renamed files.
/// </param>
internal sealed record MergeSideChanges(
    IReadOnlyList<GitFileChange> Changes, IReadOnlySet<GitPath> RemovedDirectories, IReadOnlyCollection<GitPath> AddedPaths);
