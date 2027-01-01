namespace GitEngineSharp;

/// <summary>How to cherry-pick or revert a commit.</summary>
public sealed record GitReplayOptions
{
    /// <summary>
    /// For a merge commit, the number of the parent that its changes are compared with, like "git cherry-pick --mainline". The first parent, 1,
    /// is the branch that received the merge. Null for a commit that is not a merge.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The number is not positive.</exception>
    public int? Mainline
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value ?? 1, 1, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Whether the message of a cherry-pick ends with "(cherry picked from commit ...)", like "git cherry-pick -x". As in Git, the spaces at the
    /// end of lines and the superfluous empty lines are then removed from the message. Not possible for a revert, nor
    /// if the configuration has settings such as "trailer.separators" or another "core.commentChar" than "#", which change where Git adds this line.
    /// </summary>
    public bool RecordsOrigin { get; init; }

    /// <summary>The message of the new commit, or null for the one that Git gives. A final line feed is added if there is none.</summary>
    /// <exception cref="ArgumentException">The message contains NUL.</exception>
    public string? Message { get; init => field = value is null ? null : Objects.GitText.PrepareMessage(value, nameof(value)); }

    /// <summary>
    /// Who wrote the change. By default, the author of the original commit with its date for a cherry-pick. For a revert,
    /// <see cref="Committer"/> or, failing that, what the environment variables such as GIT_AUTHOR_NAME and the configuration say.
    /// </summary>
    public GitIdentity? Author { get; init; }

    /// <summary>
    /// Who creates the commit, with the date. By default, what the environment variables such as GIT_COMMITTER_NAME and the configuration say. A
    /// repository in memory has no configuration: this is then required.
    /// </summary>
    public GitIdentity? Committer { get; init; }

    /// <summary>
    /// How to merge, or null for the configuration of the repository, then the default options of Git. By default, the labels are those of Git:
    /// "HEAD" for the commit that receives the changes, and the short ID and the title of the other ones. Unlike in Git, the ID always has 7
    /// digits and the title at most 4,096 characters: files with conflict markers, and thus the merged tree, can differ.
    /// </summary>
    public GitTreeMergeOptions? Merge { get; init; }
}
