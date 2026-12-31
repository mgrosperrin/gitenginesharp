namespace GitEngineSharp;

/// <summary>What to look for in a working tree.</summary>
public sealed record GitStatusOptions
{
    /// <summary>Which untracked files to list, or null to follow the setting "status.showUntrackedFiles".</summary>
    public GitUntrackedFilesMode? UntrackedFiles { get; init; }

    /// <summary>Which ignored files to list. They can only be listed together with the untracked ones.</summary>
    public GitIgnoredFilesMode IgnoredFiles { get; init; }

    /// <summary>
    /// Whether to record in the index that some files were compared and have not changed, as Git does. The next commands are then faster, and
    /// nothing else changes. If this is impossible, for example because another program is using the index, nothing is recorded.
    /// </summary>
    public bool UpdatesIndex { get; init; } = true;
}
