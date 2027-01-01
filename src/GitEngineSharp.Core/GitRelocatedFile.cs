namespace GitEngineSharp;

/// <summary>A file that a merge moved, because the other side has renamed the directory that contained it.</summary>
/// <param name="Path">The path that its side gave to it.</param>
/// <param name="NewPath">The path in the merged tree.</param>
public readonly record struct GitRelocatedFile(GitPath Path, GitPath NewPath);
