namespace GitEngineSharp;

/// <summary>How to rebase commits.</summary>
public sealed record GitRebaseOptions
{
    /// <summary>
    /// Who creates the commits, with the date. By default, what the environment variables such as GIT_COMMITTER_NAME and the configuration say, with
    /// the same date for all the commits. A repository in memory has no configuration: this is then required. The plan does not need it.
    /// </summary>
    public GitIdentity? Committer { get; init; }

    /// <summary>How to merge, or null for the configuration of the repository, then the default options of Git. See <see cref="GitReplayOptions.Merge"/>.</summary>
    public GitTreeMergeOptions? Merge { get; init; }

    /// <summary>The largest number of commits to rebase, merges included. Beyond it, a <see cref="GitException"/> is thrown.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The number is negative.</exception>
    public int MaxCommits { get; init => field = CheckLimit(value); } = 1000;

    /// <summary>
    /// The largest number of commits of the other branch to compare with those to rebase, in order to find the ones that it already has. Beyond it, a
    /// <see cref="GitException"/> is thrown.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The number is negative.</exception>
    public int MaxComparedCommits { get; init => field = CheckLimit(value); } = 100_000;

    private static int CheckLimit(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        return value;
    }
}
