using GitEngineSharp.Objects;

namespace GitEngineSharp.Merging;

/// <summary>Creates the trees of a merge from our tree. Directories in which nothing differs from it are not read.</summary>
/// <param name="objects">The objects of the repository, to which the trees are added.</param>
internal sealed class MergedTreeWriter(MergeObjects objects)
{
    /// <summary>Changes some paths of a tree.</summary>
    /// <param name="treeId">The tree.</param>
    /// <param name="changes">What to put at each path, or null to remove what is there.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The new tree.</returns>
    /// <exception cref="GitInvalidDataException">A directory to write contains a dangerous or duplicated name.</exception>
    /// <exception cref="InvalidOperationException">A file would be lost, because something else is at its path without a change that says so.</exception>
    public GitTree Write(ObjectId treeId, IReadOnlyDictionary<GitPath, GitTreeEntry?> changes, CancellationToken cancellationToken)
    {
        var root = new Node();
        foreach (var (path, entry) in changes)
        {
            var node = root;
            for (var rest = path.Memory; !rest.IsEmpty;)
            {
                var end = rest.Span.IndexOf((byte)'/');
                node = node.GetOrAdd(new GitPath(end < 0 ? rest : rest[..end]));
                rest = end < 0 ? default : rest[(end + 1)..];
            }

            node.Entry = entry;
            node.IsChanged = true;
        }

        // From the root to the deepest directories, then in the other direction, without recursion.
        root.Open(objects.Repository.ReadTree(treeId, cancellationToken));
        var directories = new List<Node> { root };
        for (var i = 0; i < directories.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (name, child) in directories[i].Children.Where(c => c.Value.Children.Count > 0))
            {
                if (directories[i].Entries.TryGetValue(name, out var existing))
                {
                    if (existing.Mode == GitFileMode.Directory)
                    {
                        child.Open(objects.Repository.ReadTree(existing.Id, cancellationToken));
                    }
                    else if (!child.IsChanged)
                    {
                        throw CreateLostFile(name);
                    }
                }

                directories.Add(child);
            }
        }

        GitTree? result = null;
        for (var i = directories.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = Create(directories[i]);
            if (result.Entries.Count > 0)
            {
                if (directories[i].Entry is { } file)
                {
                    throw CreateLostFile(file.Name);
                }

                directories[i].Entry = new GitTreeEntry(default, GitFileMode.Directory, result.Id);
            }
        }

        return result!;
    }

    private GitTree Create(Node directory)
    {
        var entries = directory.Entries;
        foreach (var (name, child) in directory.Children)
        {
            if (child.Children.Count == 0 && entries.TryGetValue(name, out var existing) && existing.Mode == GitFileMode.Directory)
            {
                if (child.Entry is not null)
                {
                    throw CreateLostFile(name);
                }
            }
            else if (child.Entry is { } entry)
            {
                entries[name] = entry with { Name = name };
            }
            else
            {
                entries.Remove(name);
            }
        }

        foreach (var entry in entries.Values)
        {
            if (!TreeNameRules.IsAllowed(entry.Name.Bytes, entry.Mode))
            {
                throw new GitInvalidDataException(
                    $"The merged tree cannot be written: it contains '{UntrustedText.Neutralize(entry.Name.ToString())}', which is dangerous.");
            }
        }

        var tree = GitTree.Create(entries.Values, objects.Algorithm);
        objects.Add(tree);
        return tree;
    }

    private static InvalidOperationException CreateLostFile(GitPath name) =>
        new($"The merge would lose a file, because '{UntrustedText.Neutralize(name.ToString())}' is both a file and a directory.");

    /// <summary>A path that changes, or a directory that contains some.</summary>
    private sealed class Node
    {
        /// <summary>
        /// What to put at the path. For a directory, this is known once what it contains is written. If nothing is left in it, a file can take its
        /// place.
        /// </summary>
        public GitTreeEntry? Entry { get; set; }

        /// <summary>Whether the changes say what to do with the path itself.</summary>
        public bool IsChanged { get; set; }

        public Dictionary<GitPath, Node> Children { get; } = [];

        /// <summary>What the original directory contains.</summary>
        public Dictionary<GitPath, GitTreeEntry> Entries { get; } = [];

        public Node GetOrAdd(GitPath name)
        {
            if (!Children.TryGetValue(name, out var child))
            {
                Children.Add(name, child = new Node());
            }

            return child;
        }

        public void Open(GitTree tree)
        {
            foreach (var entry in tree.Entries)
            {
                if (!Entries.TryAdd(entry.Name, entry))
                {
                    throw new GitInvalidDataException(
                        $"The tree {tree.Id} cannot be merged: it contains '{UntrustedText.Neutralize(entry.Name.ToString())}' twice.");
                }
            }
        }
    }
}
