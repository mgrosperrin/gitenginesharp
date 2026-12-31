namespace GitEngineSharp;

/// <summary>Lines that both sides changed, in different ways.</summary>
/// <param name="Base">The lines of the common ancestor.</param>
/// <param name="Ours">What they became in our version.</param>
/// <param name="Theirs">What they became in their version.</param>
public sealed record GitMergeConflict(GitMergeSection Base, GitMergeSection Ours, GitMergeSection Theirs);
