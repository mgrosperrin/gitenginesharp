namespace GitEngineSharp;

/// <summary>How to create a commit.</summary>
public sealed record GitCommitOptions
{
    /// <summary>
    /// Who wrote the change, with the date. By default, the author of the commit that is amended or cherry-picked or, failing that, what the
    /// environment variables such as GIT_AUTHOR_NAME and the configuration say, with the current date.
    /// </summary>
    public GitIdentity? Author { get; init; }

    /// <summary>
    /// Who creates the commit, with the date. By default, what the environment variables such as GIT_COMMITTER_NAME and the configuration say.
    /// The log of the references always contains the default identity.
    /// </summary>
    public GitIdentity? Committer { get; init; }

    /// <summary>Whether to accept a commit that changes nothing. Without it, only a merge can have the same files as its parent.</summary>
    public bool AllowsEmpty { get; init; }

    /// <summary>Whether to replace the last commit instead of adding one, like "git commit --amend". It keeps its author by default.</summary>
    public bool Amends { get; init; }
}
