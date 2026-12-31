namespace GitEngineSharp.WorkingTree;

/// <summary>What a working tree contains besides the tracked files. The paths are sorted, and those of directories end with "/".</summary>
/// <param name="Untracked">The files that no rule ignores.</param>
/// <param name="Ignored">The others, if they were asked for.</param>
internal sealed record UntrackedFiles(IReadOnlyList<GitPath> Untracked, IReadOnlyList<GitPath> Ignored);
