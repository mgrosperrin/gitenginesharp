namespace GitEngineSharp.Staging;

/// <summary>Searches the entries of an index, sorted by path then by stage.</summary>
internal static class IndexSearch
{
    /// <summary>Finds an entry.</summary>
    /// <returns>Its position or, if there is none, the bitwise complement of the position where it would be.</returns>
    public static int Find(List<IndexEntry> entries, GitPath path, int stage)
    {
        var (start, end) = (0, entries.Count);
        while (start < end)
        {
            var middle = start + ((end - start) / 2);
            var order = entries[middle].Path.CompareTo(path);
            order = order != 0 ? order : entries[middle].Stage - stage;
            if (order == 0)
            {
                return middle;
            }

            (start, end) = order < 0 ? (middle + 1, end) : (start, middle);
        }

        return ~start;
    }

    /// <summary>Finds the entries inside a directory, among entries whose paths have a common start.</summary>
    /// <param name="entries">All the entries.</param>
    /// <param name="start">The first entry to consider.</param>
    /// <param name="end">The position after the last one.</param>
    /// <param name="offset">The size of the common start, that <paramref name="directory"/> does not contain.</param>
    /// <param name="directory">The rest of the path of the directory, without the final "/".</param>
    public static (int Start, int End) FindDirectory(List<IndexEntry> entries, int start, int end, int offset, ReadOnlySpan<byte> directory)
    {
        start = FindFirst(entries, start, end, offset, directory, (byte)'/');
        return (start, FindFirst(entries, start, end, offset, directory, '/' + 1));
    }

    /// <summary>Finds the first entry that is not before a path followed by one more byte.</summary>
    private static int FindFirst(List<IndexEntry> entries, int start, int end, int offset, ReadOnlySpan<byte> path, byte last)
    {
        while (start < end)
        {
            var middle = start + ((end - start) / 2);
            var current = entries[middle].Path.Bytes[offset..];
            var order = current[..Math.Min(current.Length, path.Length)].SequenceCompareTo(path);
            var isBefore = order < 0 || (order == 0 && (current.Length == path.Length || current[path.Length] < last));
            (start, end) = isBefore ? (middle + 1, end) : (start, middle);
        }

        return start;
    }
}
