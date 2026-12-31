namespace GitEngineSharp.Packs;

/// <summary>The bytes of a pack, in memory or in a file.</summary>
internal interface IPackStorage
{
    long Length { get; }

    /// <summary>Reads as many bytes as possible from a position. Fewer than requested means that the end is reached.</summary>
    int Read(long offset, Span<byte> destination);

    void Append(ReadOnlySpan<byte> data);

    /// <summary>Replaces bytes that exist.</summary>
    void Overwrite(long offset, ReadOnlySpan<byte> data);

    /// <summary>Removes the end.</summary>
    void Truncate(long length);
}
