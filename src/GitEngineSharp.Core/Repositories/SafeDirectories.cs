using GitEngineSharp.Configuration;
using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>
/// Refuses the repositories of other users, like Git: their configuration could be made to harm the user who opens them. This happens
/// before their configuration is read.
/// </summary>
internal static class SafeDirectories
{
    /// <param name="location">The repository.</param>
    /// <param name="configuration">The configuration outside the repository, the only one that can declare exceptions.</param>
    /// <param name="home">The home directory, or null if it is unknown.</param>
    /// <param name="isOwned">Whether the current user owns a file or directory.</param>
    /// <exception cref="GitException">The repository belongs to someone else.</exception>
    public static void Check(RepositoryLocation location, GitConfiguration configuration, string? home, Func<string, bool> isOwned)
    {
        string?[] paths = [location.GitFile, location.ParentDirectory, location.GitDirectory];
        if (paths.OfType<string>().All(isOwned))
        {
            return;
        }

        var directory = RealPath.Resolve(location.ParentDirectory ?? location.GitDirectory);
        if (!IsAllowed(directory, configuration, home))
        {
            throw new GitException(
                $"The repository in '{directory}' belongs to another user. If you trust it, run: git config --global --add safe.directory \"{directory.Replace('\\', '/')}\"");
        }
    }

    private static bool IsAllowed(string directory, GitConfiguration configuration, string? home)
    {
        var isAllowed = false;
        foreach (var value in configuration.GetAll("safe.directory").Select(e => e.Value))
        {
            if (string.IsNullOrEmpty(value))
            {
                // Cancels the previous ones.
                isAllowed = false;
            }
            else if (value == "*")
            {
                isAllowed = true;
            }
            else if (ConfigurationValue.ExpandPath(value, home) is { } path)
            {
                isAllowed |= IsMatch(directory, path);
            }
        }

        return isAllowed;
    }

    private static bool IsMatch(string directory, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (path == ".")
        {
            path = Directory.GetCurrentDirectory();
        }

        var isParent = path.EndsWith("/*", StringComparison.Ordinal);
        path = isParent ? path[..^1] : path;
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        var allowed = Path.TrimEndingDirectorySeparator(RealPath.Resolve(path));
        return isParent
            ? directory.StartsWith(Path.EndsInDirectorySeparator(allowed) ? allowed : allowed + Path.DirectorySeparatorChar, comparison)
            : directory.Equals(allowed, comparison);
    }
}
