namespace GitEngineSharp;

/// <summary>Which changes to list between two versions.</summary>
public sealed class GitDiffOptions
{
    /// <summary>
    /// Files or directories, or nothing to compare everything. As in Git, a final "/" excludes files. Special characters have no meaning.
    /// </summary>
    public IReadOnlyCollection<GitPath> Paths { get; init; } = [];
}
