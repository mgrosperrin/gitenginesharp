namespace GitEngineSharp.Merging;

/// <summary>Finds what is at a path of a tree. Directories are read once, and only if they are needed.</summary>
/// <param name="repository">The repository.</param>
/// <param name="root">The tree, or null for an empty one.</param>
internal sealed class TreeLookup(GitRepository repository, ObjectId? root)
{
    private readonly Node _root = new(new GitTreeEntry(default, GitFileMode.Directory, root ?? default));

    /// <summary>Returns the entry of a path, or null if there is nothing. The root is a directory.</summary>
    public GitTreeEntry? Find(GitPath path, CancellationToken cancellationToken)
    {
        var node = root is null && !path.IsEmpty ? null : _root;
        for (var rest = path.Memory; node is not null && !rest.IsEmpty;)
        {
            var end = rest.Span.IndexOf((byte)'/');
            node = Open(node, cancellationToken)?.GetValueOrDefault(new GitPath(end < 0 ? rest : rest[..end]));
            rest = end < 0 ? default : rest[(end + 1)..];
        }

        return node?.Entry;
    }

    private Dictionary<GitPath, Node>? Open(Node node, CancellationToken cancellationToken)
    {
        if (node.Entry.Mode == GitFileMode.Directory && node.Children is null)
        {
            node.Children = [];
            foreach (var entry in repository.ReadTree(node.Entry.Id, cancellationToken).Entries)
            {
                // A hostile tree can have the same name twice.
                node.Children.TryAdd(entry.Name, new Node(entry));
            }
        }

        return node.Children;
    }

    private sealed class Node(GitTreeEntry entry)
    {
        public GitTreeEntry Entry { get; } = entry;

        public Dictionary<GitPath, Node>? Children { get; set; }
    }
}
