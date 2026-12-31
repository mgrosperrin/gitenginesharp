using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace GitEngineSharp.Packs;

/// <summary>
/// The content of an index file. The parts that were read are kept, since all the searches go through the same ones. Several threads can
/// use it. The file is not mapped in memory: the program would crash if another one shortened it.
/// </summary>
internal sealed class IndexData : IDisposable
{
    private const int BlockLength = 16 * 1024;

    // Enough for more than a billion objects. A file can seem huge without occupying any space on the disk.
    private const long MaxLength = 64L * 1024 * 1024 * 1024;

    private readonly FileStream _file;
    private readonly SafeFileHandle _handle;
    private readonly string _path;
    private readonly byte[]?[] _blocks;

    /// <exception cref="IOException">The file cannot be opened.</exception>
    public IndexData(string path)
    {
        _path = path;

        // The stream is only used to open the file.
        _file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 0, FileOptions.RandomAccess);
        _handle = _file.SafeFileHandle;
        Length = _file.Length;
        if (Length > MaxLength)
        {
            _file.Dispose();
            throw CreateCorrupted();
        }

        _blocks = new byte[(Length + BlockLength - 1) / BlockLength][];
    }

    public long Length { get; }

    /// <summary>Reads bytes at a position.</summary>
    /// <exception cref="GitInvalidDataException">They are not all in the file.</exception>
    public void Read(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset > Length - destination.Length)
        {
            throw CreateCorrupted();
        }

        while (!destination.IsEmpty)
        {
            var source = GetBlock(offset / BlockLength).AsSpan((int)(offset % BlockLength));
            source = source[..Math.Min(source.Length, destination.Length)];
            source.CopyTo(destination);
            destination = destination[source.Length..];
            offset += source.Length;
        }
    }

    public uint ReadUInt32(long offset)
    {
        Span<byte> bytes = stackalloc byte[4];
        Read(offset, bytes);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    public ulong ReadUInt64(long offset)
    {
        Span<byte> bytes = stackalloc byte[8];
        Read(offset, bytes);
        return BinaryPrimitives.ReadUInt64BigEndian(bytes);
    }

    public ObjectId ReadId(long offset, GitHashAlgorithm algorithm)
    {
        Span<byte> bytes = stackalloc byte[ObjectId.GetByteLength(algorithm)];
        Read(offset, bytes);
        return new ObjectId(bytes);
    }

    public GitInvalidDataException CreateCorrupted() => new($"The file '{_path}' is corrupted.");

    public void Dispose() => _file.Dispose();

    private byte[] GetBlock(long index)
    {
        if (Volatile.Read(ref _blocks[index]) is { } known)
        {
            return known;
        }

        var offset = index * BlockLength;
        var block = new byte[Math.Min(BlockLength, Length - offset)];
        for (var total = 0; total < block.Length;)
        {
            var read = RandomAccess.Read(_handle, block.AsSpan(total), offset + total);
            total += read > 0 ? read : throw CreateCorrupted();
        }

        // Two threads can read the same block, which has no consequence.
        Volatile.Write(ref _blocks[index], block);
        return block;
    }
}
