namespace GitEngineSharp;

/// <summary>How to create a repository.</summary>
public sealed record GitRepositoryCreationOptions
{
    /// <summary>Whether to create a repository without a working directory, such as those of a server.</summary>
    public bool IsBare { get; init; }

    /// <summary>The short name of the first branch, or null to use "init.defaultBranch", and "master" if it is not set.</summary>
    public string? FirstBranch { get; init; }

    /// <summary>The hash algorithm, or null to use "init.defaultObjectFormat", and SHA-1 if it is not set.</summary>
    public GitHashAlgorithm? HashAlgorithm { get; init; }

    /// <summary>What the operations on this repository do with features that are not supported, or null to fail.</summary>
    public GitRepositoryOptions? RepositoryOptions { get; init; }
}
