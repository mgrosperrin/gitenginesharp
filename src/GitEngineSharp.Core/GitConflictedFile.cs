namespace GitEngineSharp;

/// <summary>A path of a merge that needs a decision, with the versions to choose from, as "git ls-files --unmerged" lists them.</summary>
/// <param name="Path">The path in the merged tree. Nothing is there if the file was renamed.</param>
/// <param name="Base">
/// The version of the common ancestor (stage 1), or null if there is none. For all the versions, the path is the one that the file had there,
/// except if both sides have given it the same new path: it is then the path of the three versions.
/// </param>
/// <param name="Ours">
/// Our version (stage 2), or null if there is none. If a renamed file meets another one, or was renamed twice, this is already a merge of what both
/// sides changed.
/// </param>
/// <param name="Theirs">Their version (stage 3), or null if there is none.</param>
public sealed record GitConflictedFile(GitPath Path, GitFileVersion? Base, GitFileVersion? Ours, GitFileVersion? Theirs);
