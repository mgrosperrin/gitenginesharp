namespace GitEngineSharp.Packs;

/// <summary>A pack in memory. It grows by blocks, so that it is never copied and can exceed 2 GB.</summary>
internal sealed class MemoryPackStorage : IPackStorage
{
    private const int BlockLength = 256 * 1024;

    private readonly List<byte[]> _blocks = [];

    public long Length { get; private set; }

    public int Read(long offset, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var total = (int)Math.Clamp(Length - offset, 0, destination.Length);
        for (var read = 0; read < total;)
        {
            var source = GetBlock(offset + read);
            source = source[..Math.Min(source.Length, total - read)];
            source.CopyTo(destination[read..]);
            read += source.Length;
        }

        return total;
    }

    public void Append(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            if (Length == (long)_blocks.Count * BlockLength)
            {
                _blocks.Add(GC.AllocateUninitializedArray<byte>(BlockLength));
            }

            var destination = GetBlock(Length);
            var written = Math.Min(destination.Length, data.Length);
            data[..written].CopyTo(destination);
            data = data[written..];
            Length += written;
        }
    }

    public void Overwrite(long offset, ReadOnlySpan<byte> data)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset + data.Length, Length);
        while (!data.IsEmpty)
        {
            var destination = GetBlock(offset);
            var written = Math.Min(destination.Length, data.Length);
            data[..written].CopyTo(destination);
            data = data[written..];
            offset += written;
        }
    }

    public void Truncate(long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Length);
        var count = (int)((length + BlockLength - 1) / BlockLength);
        _blocks.RemoveRange(count, _blocks.Count - count);
        Length = length;
    }

    /// <summary>The rest of the block that contains a position.</summary>
    private Span<byte> GetBlock(long offset) => _blocks[(int)(offset / BlockLength)].AsSpan((int)(offset % BlockLength));
}
