using System.Text;

namespace GitEngineSharp.Packs;

/// <summary>
/// The "multi-pack-index" file, which avoids searching an object in each pack. Several threads can use it. It only tells in which pack an
/// object is: its position comes from the index of the pack, which always exists.
/// </summary>
internal sealed class MultiPackIndex : IDisposable
{
    private const uint Signature = 0x4D494458; // "MIDX"
    private const int HeaderLength = 12;
    private const int ChunkEntryLength = 12;

    private readonly IndexData _data;
    private readonly SortedIds _ids;
    private readonly long _packsOffset;

    /// <exception cref="IOException">The file cannot be opened.</exception>
    /// <exception cref="GitInvalidDataException">The file is invalid, or uses an unknown version.</exception>
    public MultiPackIndex(string path, GitHashAlgorithm algorithm)
    {
        _data = new IndexData(path);
        try
        {
            Span<byte> header = stackalloc byte[HeaderLength];
            _data.Read(0, header);
            var (version, hash, chunkCount, baseCount) = (header[4], header[5], header[6], header[7]);
            if (_data.ReadUInt32(0) != Signature || version is not (1 or 2) || baseCount != 0
                || hash != (algorithm == GitHashAlgorithm.Sha1 ? 1 : 2))
            {
                throw new GitInvalidDataException($"The format of the file '{path}' is unknown.");
            }

            var chunks = ReadChunks(chunkCount);
            var idLength = ObjectId.GetByteLength(algorithm);
            var fanOut = GetChunk(chunks, "OIDF"u8);
            var ids = GetChunk(chunks, "OIDL"u8);
            var offsets = GetChunk(chunks, "OOFF"u8);
            if (fanOut.Length != SortedIds.FanOutLength)
            {
                throw _data.CreateCorrupted();
            }

            _ids = new SortedIds(_data, algorithm, fanOut.Offset, ids.Offset, idLength);
            if (ids.Length != _ids.Count * idLength || offsets.Length != _ids.Count * 2 * sizeof(uint))
            {
                throw _data.CreateCorrupted();
            }

            _packsOffset = offsets.Offset;
            PackNames = ReadNames(GetChunk(chunks, "PNAM"u8), _data.ReadUInt32(8));
        }
        catch
        {
            _data.Dispose();
            throw;
        }
    }

    /// <summary>The names of the packs, without extension.</summary>
    public IReadOnlyList<string> PackNames { get; }

    /// <summary>The name of the pack that contains an object, or null if none of them does.</summary>
    /// <exception cref="GitInvalidDataException">The file is corrupted.</exception>
    public string? FindPack(ObjectId id)
    {
        if (_ids.Find(id) is not { } position)
        {
            return null;
        }

        var pack = _data.ReadUInt32(_packsOffset + (position * 2 * sizeof(uint)));
        return pack < PackNames.Count ? PackNames[(int)pack] : throw _data.CreateCorrupted();
    }

    public void Dispose() => _data.Dispose();

    private Dictionary<uint, (long Offset, long Length)> ReadChunks(int count)
    {
        var chunks = new Dictionary<uint, (long Offset, long Length)>();
        for (var i = 0; i < count; i++)
        {
            // The next line of the table, even after the last chunk, gives the end.
            var place = HeaderLength + (i * ChunkEntryLength);
            var start = _data.ReadUInt64(place + sizeof(uint));
            var end = _data.ReadUInt64(place + ChunkEntryLength + sizeof(uint));
            if (start > end || end > (ulong)_data.Length || !chunks.TryAdd(_data.ReadUInt32(place), ((long)start, (long)(end - start))))
            {
                throw _data.CreateCorrupted();
            }
        }

        return chunks;
    }

    private (long Offset, long Length) GetChunk(Dictionary<uint, (long Offset, long Length)> chunks, ReadOnlySpan<byte> name) =>
        chunks.TryGetValue(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(name), out var chunk) ? chunk : throw _data.CreateCorrupted();

    private List<string> ReadNames((long Offset, long Length) chunk, uint count)
    {
        // Enough for hundreds of thousands of packs.
        const int MaxLength = 32 * 1024 * 1024;
        const string Extension = ".idx";
        if (chunk.Length > MaxLength)
        {
            throw _data.CreateCorrupted();
        }

        var bytes = new byte[chunk.Length];
        _data.Read(chunk.Offset, bytes);
        var names = new List<string>();
        for (var rest = bytes.AsSpan(); names.Count < count;)
        {
            var end = rest.IndexOf((byte)0);
            if (end <= Extension.Length)
            {
                throw _data.CreateCorrupted();
            }

            // The name is only compared with those of the files that exist: it is never a path to open.
            var name = Encoding.UTF8.GetString(rest[..end]);
            names.Add(name.EndsWith(Extension, StringComparison.Ordinal) ? name[..^Extension.Length] : throw _data.CreateCorrupted());
            rest = rest[(end + 1)..];
        }

        return names;
    }
}
