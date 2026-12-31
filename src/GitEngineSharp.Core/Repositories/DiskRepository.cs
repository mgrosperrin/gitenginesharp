using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.References;

namespace GitEngineSharp.Repositories;

/// <summary>A repository on the disk: its directories, its format and its configuration.</summary>
internal sealed class DiskRepository
{
    private DiskRepository(
        RepositoryLocation location,
        RepositoryFormat format,
        string? workTree,
        GitConfiguration configuration,
        GitRepositoryOptions options,
        IdentityResolver identities)
    {
        Location = location;
        Format = format;
        WorkTree = workTree;
        Configuration = configuration;
        Options = options;
        Identities = identities;
        SharedPermissions = SharedPermissions.Read(configuration);
    }

    public RepositoryLocation Location { get; }

    public RepositoryFormat Format { get; }

    /// <summary>The working tree, or null for a bare repository.</summary>
    public string? WorkTree { get; }

    public GitConfiguration Configuration { get; }

    public GitRepositoryOptions Options { get; }

    /// <summary>Tells who is changing the repository.</summary>
    public IdentityResolver Identities { get; }

    /// <summary>The permissions to apply to new files, or null for the default ones.</summary>
    public SharedPermissions? SharedPermissions { get; }

    /// <summary>Opens a repository.</summary>
    /// <param name="path">The working tree, or the directory of the repository. The parent directories are not searched.</param>
    /// <param name="options">What to do with features that are not supported.</param>
    /// <param name="environment">What the environment variables say.</param>
    /// <exception cref="GitException">There is no repository, or it belongs to another user, is invalid or has an unsupported format.</exception>
    public static DiskRepository Open(string path, GitRepositoryOptions options, RepositoryEnvironment environment)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var location = RepositoryLocation.Find(path) ?? throw new GitException($"There is no Git repository in '{path}'.");
        SafeDirectories.Check(location, new GitConfiguration(environment.Sources), environment.Sources.Home, environment.IsOwned);
        var format = RepositoryFormat.Read(location);
        var workTree = location.GetWorkTree(format);
        var configuration = new GitConfiguration(environment.Sources with
        {
            GitDirectory = location.GitDirectory,
            GivenGitDirectory = location.GivenGitDirectory,
            CommonDirectory = location.CommonDirectory,
            WorkTree = workTree,
            GetBranch = () => FindBranch(location, format),
        });
        return new DiskRepository(location, format, workTree, configuration, options, new IdentityResolver(configuration, environment.GetVariable));
    }

    /// <summary>Finds the repository that contains a directory, searching its parents, like Git.</summary>
    /// <param name="path">Any directory.</param>
    /// <param name="environment">What the environment variables say.</param>
    /// <returns>The path to open, or null if there is no repository.</returns>
    /// <exception cref="GitException">
    /// A ".git" file is invalid, or the configuration forbids using a bare repository that was not designated explicitly.
    /// </exception>
    public static string? Find(string path, RepositoryEnvironment environment)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        for (var directory = RealPath.Resolve(path); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            // The first directory is examined in any case.
            if (environment.CeilingDirectories.Contains(directory) && directory != RealPath.Resolve(path))
            {
                return null;
            }

            if (RepositoryLocation.Find(directory) is not { } location)
            {
                continue;
            }

            var isInsideOther = location.GitDirectory.Replace('\\', '/') is var gitDirectory
                && (gitDirectory.Contains("/.git/worktrees/", StringComparison.Ordinal) || gitDirectory.Contains("/.git/modules/", StringComparison.Ordinal));
            if (location.ParentDirectory is null
                && !isInsideOther
                && new GitConfiguration(environment.Sources).GetString("safe.bareRepository") == "explicit")
            {
                throw new GitException($"The configuration 'safe.bareRepository' forbids using the bare repository '{directory}' without designating it.");
            }

            return directory;
        }

        return null;
    }

    /// <summary>Gives the current branch, on which some parts of the configuration can depend.</summary>
    private static string? FindBranch(RepositoryLocation location, RepositoryFormat format)
    {
        RepositoryFormat.ThrowIfReftable(location, format);
        return new LooseReferences(location, format.HashAlgorithm).FindBranch();
    }
}
