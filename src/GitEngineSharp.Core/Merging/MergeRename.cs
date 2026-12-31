namespace GitEngineSharp.Merging;

/// <summary>A file that a side has renamed.</summary>
/// <param name="Side">The side.</param>
/// <param name="OldPath">The path in the common ancestor.</param>
/// <param name="NewPath">The path in the merged tree. It is not that of the side if the file followed a directory renamed by the other one.</param>
internal readonly record struct MergeRename(MergeSide Side, GitPath OldPath, GitPath NewPath);
