namespace GitEngineSharp;

/// <summary>How to look for the nearest tag.</summary>
public sealed class GitNearestTagOptions
{
    /// <summary>
    /// Whether to consider lightweight tags too, like "git describe --tags". By default, only annotated tags are considered. If a commit
    /// has several tags, an annotated one is preferred, then the most recent one.
    /// </summary>
    public bool IncludesLightweightTags { get; init; }

    /// <summary>Which tags to consider, or null for all of them. The names are complete: "refs/tags/v1.0.0".</summary>
    public Func<GitReference, bool>? Filter { get; init; }

    /// <summary>Whether to follow only the first parent of merges: tags of merged branches are not considered.</summary>
    public bool FirstParentOnly { get; init; }
}
