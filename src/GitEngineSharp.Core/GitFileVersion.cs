namespace GitEngineSharp;

/// <summary>A file at a given moment: a regular file, a symbolic link or a submodule, but not a directory.</summary>
/// <param name="Path">The path from the root of the repository. It comes from the repository and can be hostile, such as "../a".</param>
/// <param name="Mode">What the file is.</param>
/// <param name="Id">The blob or, for a submodule, the commit.</param>
public readonly record struct GitFileVersion(GitPath Path, GitFileMode Mode, ObjectId Id);
