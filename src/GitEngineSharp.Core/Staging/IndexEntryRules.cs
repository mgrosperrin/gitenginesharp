using GitEngineSharp.Objects;

namespace GitEngineSharp.Staging;

/// <summary>What the entries of an index must respect, so that no file is written outside the working tree or inside ".git".</summary>
internal static class IndexEntryRules
{
    /// <summary>Longer paths exist on no system. A compressed index could otherwise contain a huge number of huge paths.</summary>
    public const int MaxPathLength = 65535;

    // Default value of "core.maxTreeDepth": beyond it, Git refuses to read the tree.
    private const int MaxDepth = 2048;

    public static bool IsAllowedPath(GitPath path, GitFileMode mode)
    {
        var rest = path.Bytes;
        if (rest.Length > MaxPathLength)
        {
            return false;
        }

        for (var depth = 1; depth <= MaxDepth; depth++)
        {
            var slash = rest.IndexOf((byte)'/');
            if (slash < 0)
            {
                return TreeNameRules.IsAllowed(rest, mode);
            }

            if (!TreeNameRules.IsAllowed(rest[..slash], GitFileMode.Directory))
            {
                return false;
            }

            rest = rest[(slash + 1)..];
        }

        return false;
    }

    public static bool IsAllowedMode(GitFileMode mode) =>
        mode is GitFileMode.File or GitFileMode.Executable or GitFileMode.SymbolicLink or GitFileMode.Submodule;

    /// <summary>Checks all the entries of an index that comes from outside.</summary>
    /// <exception cref="GitInvalidDataException">An entry is invalid, or incompatible with another one.</exception>
    public static void Check(List<IndexEntry> entries, CancellationToken cancellationToken)
    {
        // The merged entries whose path is the start of the current one.
        var starts = new Stack<GitPath>();
        IndexEntry? previous = null;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsAllowedMode(entry.Mode))
            {
                throw new GitInvalidDataException($"The index contains an entry with an invalid mode: {Show(entry)}.");
            }

            if (!IsAllowedPath(entry.Path, entry.Mode))
            {
                throw new GitInvalidDataException($"The index contains a path that is not allowed: {Show(entry)}.");
            }

            var order = previous is null ? 1 : entry.Path.CompareTo(previous.Path);
            if (order < 0 || (order == 0 && (previous!.Stage == 0 || entry.Stage <= previous.Stage)))
            {
                throw new GitInvalidDataException($"The index contains entries that are duplicated or not sorted: {Show(entry)}.");
            }

            previous = entry;
            if (entry.Stage != 0)
            {
                continue;
            }

            while (starts.TryPeek(out var start) && !entry.Path.Bytes.StartsWith(start.Bytes))
            {
                starts.Pop();
            }

            foreach (var start in starts)
            {
                if (entry.Path.Bytes[start.Bytes.Length] == '/')
                {
                    // Git 2.43 can write this with "git add". If the file is a link, a checkout could write outside the working tree.
                    throw new GitInvalidDataException(
                        $"The index contains both {Show(entry)} and a file that has the name of its directory. 'git rm --cached' can remove one of them.");
                }
            }

            starts.Push(entry.Path);
        }
    }

    private static string Show(IndexEntry entry) => $"'{UntrustedText.Neutralize(entry.Path.ToString())}'";
}
