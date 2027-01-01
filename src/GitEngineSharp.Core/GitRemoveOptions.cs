namespace GitEngineSharp;

/// <summary>How to remove files from the index.</summary>
public sealed record GitRemoveOptions
{
    /// <summary>Whether to leave the files in the working directory, like "git rm --cached". They are then untracked.</summary>
    public bool KeepsFiles { get; init; }

    /// <summary>Whether to remove files even if this loses changes that no commit contains, like "git rm --force".</summary>
    public bool LosesChanges { get; init; }
}
