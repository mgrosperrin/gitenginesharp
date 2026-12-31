using GitEngineSharp.Objects;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>What the operations on paths given by the application have in common.</summary>
internal static class WorkingTreePaths
{
    private const int MaxShown = 10;

    /// <summary>Checks a path, and removes its final "/".</summary>
    /// <exception cref="ArgumentException">The path does not start from the root, or cannot be in a repository.</exception>
    public static GitPath Check(GitPath path)
    {
        PathParts.Split(path);
        path = path.Bytes[^1] == '/' ? new GitPath(path.Memory[..^1]) : path;
        return IndexEntryRules.IsAllowedPath(path, GitFileMode.File)
            ? path
            : throw new ArgumentException($"A repository cannot contain the path '{Show(path)}'.", nameof(path));
    }

    /// <summary>Gives the entry of a file, or the first one if there is a conflict.</summary>
    public static IndexEntry? FindEntry(StagingIndex index, GitPath path) =>
        index.Find(path) ?? index.Find(path, 1) ?? index.Find(path, 2) ?? index.Find(path, 3);

    /// <summary>Fails if some paths prevent an operation, and names the first ones.</summary>
    /// <exception cref="GitException">There is at least one path.</exception>
    public static void ThrowIfAny(IReadOnlyCollection<GitPath> paths, string reason)
    {
        if (paths.Count > 0)
        {
            var others = paths.Count > MaxShown ? $" and {paths.Count - MaxShown} others" : "";
            throw new GitException($"{reason}: {string.Join(", ", paths.Take(MaxShown).Select(p => $"'{Show(p)}'"))}{others}. Nothing was changed.");
        }
    }

    public static string Show(GitPath path) => UntrustedText.Neutralize(path.ToString());
}
