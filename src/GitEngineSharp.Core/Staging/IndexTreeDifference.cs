namespace GitEngineSharp.Staging;

/// <summary>A path that a tree and an index do not have in the same state.</summary>
/// <param name="Path">The full path.</param>
/// <param name="Tree">What the tree has, or null. Only the last part of the path is in its name.</param>
/// <param name="Index">What the index has, or null. For a conflict, its first entry.</param>
internal readonly record struct IndexTreeDifference(GitPath Path, GitTreeEntry? Tree, IndexEntry? Index);
