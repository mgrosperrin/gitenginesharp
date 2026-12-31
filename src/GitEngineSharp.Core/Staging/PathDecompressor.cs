namespace GitEngineSharp.Staging;

/// <summary>Restores the paths of the version 4 of the index, in which each one only contains its difference with the previous one.</summary>
internal sealed class PathDecompressor(int fileLength)
{
    private const int BlockLength = 64 * 1024;
    private const int MinLimit = 16 * 1024 * 1024;

    // Far more than what a real index contains. A hostile one could otherwise fill the memory.
    private readonly long _limit = Math.Max(MinLimit, 16L * fileLength);
    private long _total;
    private Memory<byte> _block;
    private ReadOnlyMemory<byte> _previous;

    /// <summary>Restores a path.</summary>
    /// <param name="removedLength">The number of bytes to remove from the end of the previous path.</param>
    /// <param name="end">The bytes to add then.</param>
    public ReadOnlyMemory<byte> Add(int removedLength, ReadOnlySpan<byte> end)
    {
        var length = _previous.Length - removedLength + end.Length;
        _total += length;
        if (removedLength > _previous.Length || length > IndexEntryRules.MaxPathLength || _total > _limit)
        {
            throw new GitInvalidDataException("The index contains a path that is too long or incorrectly compressed.");
        }

        // The paths are gathered in blocks to avoid one allocation for each.
        if (length > _block.Length)
        {
            _block = new byte[Math.Max(BlockLength, length)];
        }

        var path = _block[..length];
        _block = _block[length..];
        _previous[..^removedLength].CopyTo(path);
        end.CopyTo(path.Span[(length - end.Length)..]);
        _previous = path;
        return path;
    }
}
