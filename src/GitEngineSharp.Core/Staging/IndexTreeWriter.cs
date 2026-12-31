namespace GitEngineSharp.Staging;

/// <summary>Makes the trees of an index, using those that are already known.</summary>
internal sealed class IndexTreeWriter(StagingIndex index, CacheTree root, Func<ObjectId, bool> contains)
{
    private readonly List<GitTree> _trees = [];

    public IndexTrees Write(CancellationToken cancellationToken)
    {
        foreach (var entry in index.Entries)
        {
            if (entry.Stage != 0)
            {
                throw new GitException($"The index contains a conflict: '{UntrustedText.Neutralize(entry.Path.ToString())}'.");
            }
        }

        if (IsKnown(root))
        {
            return new IndexTrees(root.Id, _trees);
        }

        // Without recursion: the depth comes from the paths.
        var directories = new Stack<Directory>([new Directory(root, default, 0)]);
        var position = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = directories.Peek();
            if (position < index.Entries.Length && index.Entries[position].Path.Bytes.StartsWith(directory.Prefix.Span))
            {
                position = Add(directories, directory, position);
                continue;
            }

            directories.Pop();
            var tree = Complete(directory, position);
            if (directories.Count == 0)
            {
                return new IndexTrees(tree.Id, _trees);
            }

            // Git does not write a directory that only contains paths without content.
            if (!directory.IsIncomplete || tree.Entries.Count > 0)
            {
                directories.Peek().Entries.Add(new GitTreeEntry(directory.Name, GitFileMode.Directory, tree.Id));
            }

            directories.Peek().IsIncomplete |= directory.IsIncomplete;
        }
    }

    private bool IsKnown(CacheTree tree) => tree.EntryCount >= 0 && contains(tree.Id);

    /// <summary>Adds an entry or a known subdirectory to a directory, or starts an unknown subdirectory.</summary>
    /// <returns>The position of the next entry.</returns>
    private int Add(Stack<Directory> directories, Directory directory, int position)
    {
        var entry = index.Entries[position];
        var name = entry.Path.Memory[directory.Prefix.Length..];
        var slash = name.Span.IndexOf((byte)'/');
        if (slash >= 0)
        {
            var childName = new GitPath(name[..slash]);
            directory.Children.Add(childName);
            var child = directory.Cache.GetChild(childName);
            if (IsKnown(child))
            {
                directory.Entries.Add(new GitTreeEntry(childName, GitFileMode.Directory, child.Id));
                return position + child.EntryCount;
            }

            directories.Push(new Directory(child, entry.Path.Memory[..(directory.Prefix.Length + slash + 1)], position) { Name = childName });
            return position;
        }

        if (entry.IsIntentToAdd)
        {
            directory.IsIncomplete = true;
            return position + 1;
        }

        if (entry.Id.IsNull || (entry.Mode != GitFileMode.Submodule && !contains(entry.Id)))
        {
            throw new GitObjectNotFoundException($"The object {entry.Id} of '{UntrustedText.Neutralize(entry.Path.ToString())}' does not exist.");
        }

        directory.Entries.Add(new GitTreeEntry(new GitPath(name), entry.Mode, entry.Id));
        return position + 1;
    }

    private GitTree Complete(Directory directory, int position)
    {
        var tree = GitTree.Create(directory.Entries, index.Algorithm);
        _trees.Add(tree);
        directory.Cache.KeepChildren(directory.Children);
        if (directory.IsIncomplete)
        {
            directory.Cache.Forget();
        }
        else
        {
            directory.Cache.Set(tree.Id, position - directory.Start);
        }

        return tree;
    }

    /// <summary>A directory whose entries are being listed.</summary>
    private sealed class Directory(CacheTree cache, ReadOnlyMemory<byte> prefix, int start)
    {
        public CacheTree Cache => cache;

        /// <summary>The path, with a final "/" except for the root.</summary>
        public ReadOnlyMemory<byte> Prefix => prefix;

        /// <summary>The position of the first entry.</summary>
        public int Start => start;

        public GitPath Name { get; init; }

        public List<GitTreeEntry> Entries { get; } = [];

        public HashSet<GitPath> Children { get; } = [];

        /// <summary>Whether the index contains paths that are not in the tree.</summary>
        public bool IsIncomplete { get; set; }
    }
}
