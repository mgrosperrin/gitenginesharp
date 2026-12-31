using GitEngineSharp.Objects;

namespace GitEngineSharp;

/// <summary>A directory: names, modes and IDs.</summary>
public sealed class GitTree : GitObject
{
    private GitTree(ReadOnlyMemory<byte> content, GitTreeEntry[] entries, GitHashAlgorithm algorithm)
        : base(GitObjectType.Tree, content, algorithm) => Entries = Array.AsReadOnly(entries);

    /// <summary>The entries, in the order in which Git stores them.</summary>
    public IReadOnlyList<GitTreeEntry> Entries { get; }

    /// <summary>Creates a tree from its entries.</summary>
    /// <param name="entries">The entries, in any order.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <returns>The tree.</returns>
    /// <remarks>Names that could harm a checkout, such as "..", ".git" or their Windows and macOS variants, are refused.</remarks>
    /// <exception cref="ArgumentException">An entry is invalid, or two entries have the same name.</exception>
    public static GitTree Create(IEnumerable<GitTreeEntry> entries, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sorted = entries.ToArray();
        var names = new HashSet<GitPath>(sorted.Length);
        foreach (var entry in sorted)
        {
            Validate(entry, algorithm);
            if (!names.Add(entry.Name))
            {
                throw new ArgumentException($"The tree has two entries named '{entry.Name}'.", nameof(entries));
            }
        }

        Array.Sort(sorted, TreeFormat.CompareEntries);
        return new GitTree(TreeFormat.Write(sorted), sorted, algorithm);
    }

    /// <summary>Reads a tree from its serialized content.</summary>
    /// <param name="content">The content of the object. It must not change afterwards.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <returns>The tree.</returns>
    /// <remarks>
    /// As in Git, names are not checked here: a hostile tree can contain "..", ".git", duplicates or a wrong order.
    /// </remarks>
    /// <exception cref="GitInvalidDataException">The content is not a tree.</exception>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public static GitTree Parse(ReadOnlyMemory<byte> content, GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1) =>
        new(content, TreeFormat.Read(content, algorithm), algorithm);

    private static void Validate(GitTreeEntry entry, GitHashAlgorithm algorithm)
    {
        if (!TreeNameRules.IsAllowed(entry.Name.Bytes, entry.Mode))
        {
            throw new ArgumentException($"'{entry.Name}' is not allowed as the name of a tree entry.", nameof(entry));
        }

        if (entry.Mode is not (GitFileMode.Directory or GitFileMode.File or GitFileMode.Executable or GitFileMode.SymbolicLink or GitFileMode.Submodule))
        {
            throw new ArgumentException($"The mode of '{entry.Name}' is invalid.", nameof(entry));
        }

        if (entry.Id.Algorithm != algorithm || entry.Id.IsNull)
        {
            throw new ArgumentException($"The ID of '{entry.Name}' is null or uses another hash algorithm.", nameof(entry));
        }
    }
}
