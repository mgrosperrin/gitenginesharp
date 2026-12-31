using GitEngineSharp.Objects;

namespace GitEngineSharp.Staging;

/// <summary>
/// Compares a tree and its subdirectories with an index, like "git diff-index --cached". The directories whose tree the index already knows
/// are not read.
/// </summary>
internal sealed class IndexTreeComparer
{
    // A few small trees that contain each other several times can describe an endless list of files.
    private const int DefaultMaxEntries = 10_000_000;
    private const int MaxDepth = 2048;

    private readonly StagingIndex _index;
    private readonly Func<ObjectId, CancellationToken, GitTree> _read;
    private readonly int _maxEntries;
    private readonly List<IndexTreeDifference> _differences = [];
    private readonly Stack<Directory> _directories = new();
    private int _entryCount;

    private IndexTreeComparer(StagingIndex index, Func<ObjectId, CancellationToken, GitTree> read, int maxEntries) =>
        (_index, _read, _maxEntries) = (index, read, maxEntries);

    /// <summary>Finds the differences, sorted by path.</summary>
    /// <param name="treeId">The tree, or null for an empty one.</param>
    /// <param name="index">
    /// The index. A conflict is always a difference. A path added without any content, like "git add --intent-to-add", counts as missing.
    /// </param>
    /// <param name="read">Reads a tree from its ID.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <param name="maxEntries">How many entries of trees can be examined.</param>
    /// <exception cref="GitInvalidDataException">A tree is not sorted, too large or too deep.</exception>
    public static List<IndexTreeDifference> Compare(
        ObjectId? treeId,
        StagingIndex index,
        Func<ObjectId, CancellationToken, GitTree> read,
        CancellationToken cancellationToken,
        int maxEntries = DefaultMaxEntries)
    {
        var comparer = new IndexTreeComparer(index, read, maxEntries);
        comparer.Enter(treeId, [], 0, index.Entries.Length, index.CacheTree, cancellationToken);
        while (comparer._directories.TryPeek(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!comparer.Advance(directory, cancellationToken))
            {
                comparer._directories.Pop();
            }
        }

        return comparer._differences;
    }

    private void Enter(ObjectId? treeId, byte[] prefix, int start, int end, CacheTree? cache, CancellationToken cancellationToken)
    {
        if (treeId is { } id && cache is not null && cache.EntryCount == end - start && cache.Id == id)
        {
            return;
        }

        if (_directories.Count > MaxDepth)
        {
            throw new GitInvalidDataException("A tree is too deep to be compared with the index.");
        }

        var entries = treeId is { } known ? _read(known, cancellationToken).Entries : [];
        for (var i = 1; i < entries.Count; i++)
        {
            if (TreeFormat.CompareEntries(entries[i - 1], entries[i]) >= 0)
            {
                throw new GitInvalidDataException($"The entries of the tree {treeId} are not sorted.");
            }
        }

        _entryCount += entries.Count;
        if (_entryCount > _maxEntries)
        {
            throw new GitInvalidDataException("A tree is too large to be compared with the index.");
        }

        _directories.Push(new Directory(entries, prefix, end, cache) { IndexPosition = start });
    }

    /// <summary>Compares the next name, or returns false if there is none.</summary>
    private bool Advance(Directory directory, CancellationToken cancellationToken)
    {
        GitTreeEntry? tree = directory.TreePosition < directory.Tree.Count ? directory.Tree[directory.TreePosition] : null;
        GitTreeEntry? index = null;
        var entry = directory.IndexPosition < directory.IndexEnd ? _index.Entries[directory.IndexPosition] : null;
        if (entry is not null)
        {
            var rest = entry.Path.Memory[directory.Prefix.Length..];
            var slash = rest.Span.IndexOf((byte)'/');
            index = slash < 0
                ? new GitTreeEntry(new GitPath(rest), entry.Mode, entry.Id)
                : new GitTreeEntry(new GitPath(rest[..slash]), GitFileMode.Directory, default);
        }

        if (tree is null && index is null)
        {
            return false;
        }

        // Both are sorted in the same way.
        var order = tree is null ? 1 : index is null ? -1 : TreeFormat.CompareEntries(tree.Value, index.Value);
        tree = order <= 0 ? tree : null;
        index = order >= 0 ? index : null;
        directory.TreePosition += tree is null ? 0 : 1;
        var (name, mode, _) = tree ?? index!.Value;
        if (index is { } other && (mode == GitFileMode.Directory) != (other.Mode == GitFileMode.Directory))
        {
            throw new GitInvalidDataException("A tree contains a name with a '/'.");
        }

        var path = new GitPath((byte[])[.. directory.Prefix, .. name.Bytes]);
        if (mode != GitFileMode.Directory)
        {
            CompareFile(directory, path, tree, index is null ? null : entry);
            return true;
        }

        var start = directory.IndexPosition;
        var cache = directory.Cache?.FindChild(name);
        directory.IndexPosition += index is null ? 0 : _index.GetEntries(path).Length;
        Enter(tree?.Id, [.. path.Bytes, (byte)'/'], start, directory.IndexPosition, cache, cancellationToken);
        return true;
    }

    private void CompareFile(Directory directory, GitPath path, GitTreeEntry? tree, IndexEntry? entry)
    {
        if (entry is not null)
        {
            // The other entries of a conflict say nothing more.
            do
            {
                directory.IndexPosition++;
            }
            while (directory.IndexPosition < directory.IndexEnd && _index.Entries[directory.IndexPosition].Path == path);
        }

        entry = entry is { IsIntentToAdd: true } ? null : entry;
        var isSame = entry is null ? tree is null : entry.Stage == 0 && tree?.Mode == entry.Mode && tree?.Id == entry.Id;
        if (!isSame)
        {
            _differences.Add(new IndexTreeDifference(path, tree, entry));
        }
    }

    /// <summary>A directory that is being compared.</summary>
    /// <param name="tree">The entries of the tree, or none if only the index has the directory.</param>
    /// <param name="prefix">The path, with a final "/" except for the root.</param>
    /// <param name="indexEnd">The position after the last entry of the index in the directory.</param>
    /// <param name="cache">The tree that the index knows for the directory, or null.</param>
    private sealed class Directory(IReadOnlyList<GitTreeEntry> tree, byte[] prefix, int indexEnd, CacheTree? cache)
    {
        public IReadOnlyList<GitTreeEntry> Tree => tree;

        public byte[] Prefix => prefix;

        public int IndexEnd => indexEnd;

        public CacheTree? Cache => cache;

        public int TreePosition { get; set; }

        public int IndexPosition { get; set; }
    }
}
