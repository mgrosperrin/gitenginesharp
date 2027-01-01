using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>Tells which paths of the working tree are in the index, whatever their state is, possibly without regard to case.</summary>
internal sealed class TrackedPaths
{
    private readonly StagingIndex _index;
    private readonly bool _ignoreCase;

    /// <param name="index">The index.</param>
    /// <param name="ignoreCase">Whether the case of ASCII letters does not matter, like "core.ignoreCase".</param>
    public TrackedPaths(StagingIndex index, bool ignoreCase)
    {
        _index = index;
        _ignoreCase = ignoreCase;
        if (ignoreCase)
        {
            var entries = new List<IndexEntry>(index.Entries.Length);
            foreach (var entry in index.Entries)
            {
                entries.Add(entry with { Path = FoldCase(entry.Path) });
            }

            entries.Sort((x, y) => x.Path.CompareTo(y.Path) is var order and not 0 ? order : x.Stage - y.Stage);
            _index = new StagingIndex(index.Algorithm, entries);
        }
    }

    /// <summary>Gives an entry of a path, or null. If there is a conflict, this is the first one.</summary>
    public IndexEntry? Find(GitPath path)
    {
        path = Fold(path);
        for (var stage = 0; stage <= 3; stage++)
        {
            if (_index.Find(path, stage) is { } entry)
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>Whether a directory contains a tracked file.</summary>
    public bool ContainsDirectory(GitPath path) => !_index.GetEntries(Fold(path)).IsEmpty;

    /// <summary>Gives the lower case of the ASCII letters of a path.</summary>
    public static GitPath FoldCase(GitPath path)
    {
        var folded = path.Bytes.ToArray();
        foreach (ref var value in folded.AsSpan())
        {
            value = value is >= (byte)'A' and <= (byte)'Z' ? (byte)(value + ('a' - 'A')) : value;
        }

        return new GitPath(folded);
    }

    private GitPath Fold(GitPath path) => _ignoreCase ? FoldCase(path) : path;
}
