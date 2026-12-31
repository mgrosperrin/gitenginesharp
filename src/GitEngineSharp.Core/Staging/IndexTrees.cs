namespace GitEngineSharp.Staging;

/// <summary>The trees made from an index.</summary>
/// <param name="Id">The ID of the root.</param>
/// <param name="Trees">
/// The trees to store: those that were not known to be in the repository. Subdirectories come before the directory that contains them.
/// </param>
internal sealed record IndexTrees(ObjectId Id, IReadOnlyList<GitTree> Trees);
