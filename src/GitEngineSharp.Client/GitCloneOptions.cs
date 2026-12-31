namespace GitEngineSharp;

/// <summary>How to clone a repository to the disk.</summary>
public sealed record GitCloneOptions
{
    /// <summary>
    /// Whether to create a repository without a working directory. As with "git clone --bare", its branches are then those of the server
    /// themselves, and a later fetch does not change them unless its configuration says so.
    /// </summary>
    public bool IsBare { get; init; }

    /// <summary>
    /// Whether to leave the working directory empty, like "git clone --no-checkout". Writing the files is not supported yet: this is
    /// required unless <see cref="IsBare"/> is true.
    /// </summary>
    public bool WithoutFiles { get; init; }

    /// <summary>What to retrieve, or null for all the branches and tags, with all their history.</summary>
    public GitFetchOptions? Fetch { get; init; }

    /// <summary>What the operations on the new repository do with features that are not supported, or null to fail.</summary>
    public GitRepositoryOptions? RepositoryOptions { get; init; }
}
