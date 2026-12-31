using System.Runtime.InteropServices;

namespace GitEngineSharp.Staging;

/// <summary>The content of the index: the files of the next commit, sorted by path then by stage. Not thread-safe.</summary>
/// <remarks>Inserting an entry moves those that follow, as in Git: entries added in order are the fastest.</remarks>
internal sealed class StagingIndex
{
    private readonly List<IndexEntry> _entries;

    /// <summary>Creates an empty index.</summary>
    public StagingIndex(GitHashAlgorithm algorithm)
        : this(algorithm, [])
    {
    }

    /// <summary>Creates an index from entries that were already checked.</summary>
    public StagingIndex(GitHashAlgorithm algorithm, List<IndexEntry> entries)
    {
        Algorithm = algorithm;
        _entries = entries;
    }

    public GitHashAlgorithm Algorithm { get; }

    /// <summary>The version of the format, or null for a new index.</summary>
    public int? Version { get; init; }

    /// <summary>Identifies the file from which the index was read.</summary>
    public IndexFingerprint Fingerprint { get; init; }

    /// <summary>The trees that match some directories, or null if none is known.</summary>
    public CacheTree? CacheTree { get; set; }

    /// <summary>The conflicts that were resolved, or null if none was recorded.</summary>
    public ResolveUndo? ResolveUndo { get; set; }

    /// <summary>
    /// Whether the file contains caches that this library does not read, such as that of the untracked files. Writing the index loses them.
    /// </summary>
    public bool HasOtherCaches { get; init; }

    /// <summary>Whether the content is no longer that of the file.</summary>
    public bool IsChanged { get; private set; }

    public ReadOnlySpan<IndexEntry> Entries => CollectionsMarshal.AsSpan(_entries);

    /// <summary>Gives the entry of a path, or null.</summary>
    public IndexEntry? Find(GitPath path, int stage = 0) => IndexSearch.Find(_entries, path, stage) is >= 0 and var position ? _entries[position] : null;

    /// <summary>Gives the entries inside a directory and its subdirectories. The result must not be used after a change.</summary>
    /// <param name="directory">The path of the directory, without the final "/". Empty for the root.</param>
    public ReadOnlySpan<IndexEntry> GetEntries(GitPath directory)
    {
        if (directory.IsEmpty)
        {
            return Entries;
        }

        var (start, end) = IndexSearch.FindDirectory(_entries, 0, _entries.Count, 0, directory.Bytes);
        return Entries[start..end];
    }

    /// <summary>
    /// Adds or replaces an entry. Removes what is incompatible with it: the conflict of this path for a merged entry, or the merged entry
    /// for a conflict; a file whose path is one of its directories, and the entries inside it if it was a directory, at the same stage.
    /// </summary>
    /// <exception cref="ArgumentException">The entry is invalid.</exception>
    public void Add(IndexEntry entry)
    {
        if (!IndexEntryRules.IsAllowedMode(entry.Mode) || !IndexEntryRules.IsAllowedPath(entry.Path, entry.Mode))
        {
            throw new ArgumentException($"The path or the mode of '{UntrustedText.Neutralize(entry.Path.ToString())}' is not allowed.", nameof(entry));
        }

        if (entry.Stage is < 0 or > 3 || entry.Id.Algorithm != Algorithm || entry.Id.IsNull)
        {
            throw new ArgumentException("The stage is invalid, or the ID is null or uses another hash algorithm.", nameof(entry));
        }

        IsChanged = true;
        CacheTree?.Invalidate(entry.Path);
        RemoveFilesAbove(entry);
        var (start, end) = IndexSearch.FindDirectory(_entries, 0, _entries.Count, 0, entry.Path.Bytes);
        RemoveWhere(start, end, e => e.Stage == entry.Stage);

        (start, end) = FindStages(entry.Path);
        RemoveWhere(start, end, e => (e.Stage == 0) != (entry.Stage == 0));
        var position = IndexSearch.Find(_entries, entry.Path, entry.Stage);
        if (position >= 0)
        {
            _entries[position] = entry;
        }
        else
        {
            _entries.Insert(~position, entry);
        }
    }

    /// <summary>Removes all the entries of a path.</summary>
    /// <returns>Whether there were any.</returns>
    public bool Remove(GitPath path)
    {
        var (start, end) = FindStages(path);
        if (start == end)
        {
            return false;
        }

        IsChanged = true;
        CacheTree?.Invalidate(path);
        RemoveWhere(start, end, _ => true);
        return true;
    }

    /// <summary>Records the properties of a file that was just compared: its content is that of its entry.</summary>
    /// <exception cref="ArgumentException">There is no merged entry for this path.</exception>
    public void SetStamp(GitPath path, FileStamp stamp)
    {
        var position = IndexSearch.Find(_entries, path, 0);
        if (position < 0)
        {
            throw new ArgumentException("The index does not contain this path.", nameof(path));
        }

        IsChanged |= _entries[position].Stamp != stamp;
        _entries[position] = _entries[position] with { Stamp = stamp, IsStampVerified = true };
    }

    /// <summary>
    /// Writes the trees of the index, like "git write-tree". The result must be stored before the index, which then refers to these trees.
    /// </summary>
    /// <param name="contains">Whether the repository contains an object.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitException">The index contains a conflict, or refers to an object that does not exist.</exception>
    public IndexTrees WriteTrees(Func<ObjectId, bool> contains, CancellationToken cancellationToken)
    {
        var isKnown = CacheTree?.EntryCount >= 0;
        var cacheTree = CacheTree ?? new CacheTree();
        var trees = new IndexTreeWriter(this, cacheTree, contains).Write(cancellationToken);
        CacheTree = cacheTree;
        IsChanged |= !isKnown || trees.Trees.Count > 0;
        return trees;
    }

    /// <summary>
    /// Whether a file could have changed after the index was written without any visible effect on its properties, because both happened
    /// during the same second.
    /// </summary>
    public bool IsRacy(IndexEntry entry) => IsRacy(entry, Fingerprint);

    /// <summary>
    /// Forgets the size of the files that could have changed without any visible effect: writing the index again makes it more recent than
    /// they are, and nothing would then show that their content must be compared.
    /// </summary>
    /// <remarks>
    /// Git compares the content here, and forgets the size only if it is different. Without that, it is compared by the next command that
    /// needs it. An empty size is also that of an empty file: Git and <see cref="FileComparer"/> then look at the ID.
    /// </remarks>
    /// <param name="replaced">The file that will be replaced, from which some entries can come.</param>
    public void ForgetRacySizes(IndexFingerprint replaced)
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            if (!entry.IsStampVerified && entry.Stamp.Size != 0 && (IsRacy(entry) || IsRacy(entry, replaced)))
            {
                entry = entry with { Stamp = entry.Stamp with { Size = 0 } };
            }
        }
    }

    private static bool IsRacy(IndexEntry entry, IndexFingerprint file) =>
        entry.Mode != GitFileMode.Submodule
        && file.ModificationSeconds is not 0 and var seconds
        && entry.Stamp.ModificationSeconds >= seconds;

    private void RemoveFilesAbove(IndexEntry entry)
    {
        var path = entry.Path.Memory;
        for (var slash = path.Span.IndexOf((byte)'/'); slash >= 0;)
        {
            var position = IndexSearch.Find(_entries, new GitPath(path[..slash]), entry.Stage);
            if (position >= 0)
            {
                RemoveWhere(position, position + 1, _ => true);
            }

            var next = path.Span[(slash + 1)..].IndexOf((byte)'/');
            slash = next < 0 ? -1 : slash + 1 + next;
        }
    }

    private (int Start, int End) FindStages(GitPath path)
    {
        var start = IndexSearch.Find(_entries, path, 0);
        start = start < 0 ? ~start : start;
        var end = start;
        while (end < _entries.Count && _entries[end].Path == path)
        {
            end++;
        }

        return (start, end);
    }

    private void RemoveWhere(int start, int end, Predicate<IndexEntry> condition)
    {
        var kept = start;
        for (var i = start; i < end; i++)
        {
            var entry = _entries[i];
            if (!condition(entry))
            {
                _entries[kept++] = entry;
            }
            else if (entry.Stage != 0)
            {
                ResolveUndo ??= new ResolveUndo();
                ResolveUndo.Record(entry);
            }
        }

        _entries.RemoveRange(kept, end - kept);
    }
}
