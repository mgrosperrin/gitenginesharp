using GitEngineSharp.Configuration;
using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>What the opening and the creation of a repository take from the environment.</summary>
internal sealed record RepositoryEnvironment
{
    /// <summary>The configuration outside any repository.</summary>
    public required ConfigurationSources Sources { get; init; }

    /// <summary>Whether the current user owns a file or directory.</summary>
    public required Func<string, bool> IsOwned { get; init; }

    /// <summary>Gives an environment variable, or null if it is not set. Only for the identity of the user.</summary>
    public required Func<string, string?> GetVariable { get; init; }

    /// <summary>The directories in which, and above which, no repository is searched, unless the search starts there.</summary>
    public IReadOnlySet<string> CeilingDirectories { get; init; } = new HashSet<string>();

    /// <summary>The directory to copy into new repositories, or null if it is not set.</summary>
    public string? TemplateDirectory { get; init; }

    /// <summary>The hash algorithm of new repositories, or null if it is not set.</summary>
    public string? DefaultHash { get; init; }

    /// <summary>The format of the references of new repositories, or null if it is not set.</summary>
    public string? DefaultReferenceFormat { get; init; }

    /// <param name="getVariable">Gives an environment variable, or null if it is not set.</param>
    public static RepositoryEnvironment Read(Func<string, string?> getVariable)
    {
        var sudoUser = getVariable("SUDO_UID");
        return new RepositoryEnvironment
        {
            Sources = ConfigurationSources.FromEnvironment(getVariable),
            IsOwned = path => FileOwner.IsCurrentUser(path, sudoUser),
            GetVariable = getVariable,
            CeilingDirectories = (getVariable("GIT_CEILING_DIRECTORIES") ?? "").Split(Path.PathSeparator)
                .Where(Path.IsPathFullyQualified)
                .Select(path => RealPath.Resolve(path))
                .ToHashSet(StringComparer.Ordinal),
            TemplateDirectory = getVariable("GIT_TEMPLATE_DIR"),
            DefaultHash = getVariable("GIT_DEFAULT_HASH"),
            DefaultReferenceFormat = getVariable("GIT_DEFAULT_REF_FORMAT"),
        };
    }
}
