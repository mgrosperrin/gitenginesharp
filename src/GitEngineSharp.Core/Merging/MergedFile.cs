namespace GitEngineSharp.Merging;

/// <summary>What the merge of the versions of a file gives.</summary>
/// <param name="Mode">The mode.</param>
/// <param name="Id">The content.</param>
/// <param name="Conflict">Why it is not complete, or null if it is.</param>
internal readonly record struct MergedFile(GitFileMode Mode, ObjectId Id, GitTreeConflictKind? Conflict);
