namespace GitEngineSharp;

/// <summary>How to change the current branch.</summary>
public sealed record GitSwitchOptions
{
    /// <summary>Whether to create the branch, like "git switch --create". It must not exist.</summary>
    public bool CreatesBranch { get; init; }

    /// <summary>The first commit of the branch to create, or null for the current one. The upstream branch is not configured.</summary>
    public ObjectId? StartPoint { get; init; }

    /// <summary>
    /// Whether to throw away the changes, like "git switch --discard-changes": <b>they are lost</b>, and so are the untracked files that are at
    /// the place of files to write. By default, changes are kept, and the switch fails if this is impossible.
    /// </summary>
    public bool DiscardsChanges { get; init; }
}
