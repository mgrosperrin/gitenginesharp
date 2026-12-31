namespace GitEngineSharp.Staging;

/// <summary>Makes an index from a tree, like "git read-tree".</summary>
internal static class IndexTreeReader
{
    // A few small trees that contain each other several times can describe an endless list of files.
    private const long DefaultMaxMemory = 2L * 1024 * 1024 * 1024;
    private const int MemoryPerEntry = 200;
    private const int MaxDepth = 2048;

    /// <summary>Reads a tree and its subdirectories.</summary>
    /// <param name="root">The tree.</param>
    /// <param name="read">Reads a tree from its ID.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <param name="previous">An index whose entries are reused if they have the same content, with what is known about their files.</param>
    /// <param name="maxMemory">About how many bytes the index can use.</param>
    /// <returns>The index.</returns>
    /// <exception cref="GitInvalidDataException">A tree contains names that are not allowed, or is too large.</exception>
    public static StagingIndex Read(
        GitTree root,
        Func<ObjectId, CancellationToken, GitTree> read,
        CancellationToken cancellationToken,
        StagingIndex? previous = null,
        long maxMemory = DefaultMaxMemory)
    {
        var entries = new List<IndexEntry>();
        var cache = new CacheTree();
        var directories = new Stack<Directory>([new Directory(root, cache, [], 0)]);
        var memory = 0L;
        while (directories.TryPeek(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (directory.Position == directory.Tree.Entries.Count)
            {
                directory.Cache.Set(directory.Tree.Id, entries.Count - directory.Start);
                directories.Pop();
                continue;
            }

            var entry = directory.Tree.Entries[directory.Position++];
            memory += MemoryPerEntry + directory.Prefix.Length + entry.Name.Bytes.Length;
            if (memory > maxMemory || directories.Count > MaxDepth)
            {
                throw new GitInvalidDataException($"The tree {root.Id} is too large or too deep for an index.");
            }

            var path = new GitPath((byte[])[.. directory.Prefix, .. entry.Name.Bytes]);
            if (entry.Mode != GitFileMode.Directory)
            {
                var known = previous?.Find(path);
                var isReused = known is { IsIntentToAdd: false } && known.Mode == entry.Mode && known.Id == entry.Id;
                entries.Add(isReused ? known! : new IndexEntry(path, entry.Mode, entry.Id));
                continue;
            }

            if (!IndexEntryRules.IsAllowedPath(path, GitFileMode.Directory))
            {
                throw new GitInvalidDataException($"A tree contains a path that is not allowed: '{UntrustedText.Neutralize(path.ToString())}'.");
            }

            directories.Push(new Directory(read(entry.Id, cancellationToken), directory.Cache.GetChild(entry.Name), [.. path.Bytes, (byte)'/'], entries.Count));
        }

        IndexEntryRules.Check(entries, cancellationToken);
        return new StagingIndex(root.Id.Algorithm, entries)
        {
            CacheTree = cache,

            // The reused entries are as recent as before, compared with the file they come from.
            Fingerprint = previous?.Fingerprint ?? default,
        };
    }

    /// <summary>A directory whose entries are being read.</summary>
    private sealed class Directory(GitTree tree, CacheTree cache, byte[] prefix, int start)
    {
        public GitTree Tree => tree;

        public CacheTree Cache => cache;

        /// <summary>The path, with a final "/" except for the root.</summary>
        public byte[] Prefix => prefix;

        /// <summary>The number of entries that come before this directory.</summary>
        public int Start => start;

        /// <summary>The next entry to read.</summary>
        public int Position { get; set; }
    }
}
