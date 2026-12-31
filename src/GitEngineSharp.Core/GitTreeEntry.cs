namespace GitEngineSharp;

/// <summary>An entry of a tree: a file, a directory or a submodule.</summary>
/// <param name="Name">The name of the entry, without its directory.</param>
/// <param name="Mode">What the entry is.</param>
/// <param name="Id">The blob, the tree or, for a submodule, the commit.</param>
public readonly record struct GitTreeEntry(GitPath Name, GitFileMode Mode, ObjectId Id);
