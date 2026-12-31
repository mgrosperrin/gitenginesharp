namespace GitEngineSharp.Packs;

/// <summary>The index of a pack: a file that gives the position of each object. Several threads can use it.</summary>
internal sealed class PackIndex : IDisposable
{
    public const uint Signature = 0xFF744F63; // "\377tOc"

    /// <summary>In version 2, marks an offset that does not fit and is in another table.</summary>
    public const uint LargeOffset = 0x8000_0000;

    private const int HeaderLength = 8;
    private readonly IndexData _data;
    private readonly SortedIds _ids;
    private readonly int _idLength;
    private readonly bool _isVersion1;

    /// <exception cref="IOException">The file cannot be opened.</exception>
    /// <exception cref="GitInvalidDataException">The file is not a valid index.</exception>
    public PackIndex(string path, GitHashAlgorithm algorithm)
    {
        _idLength = ObjectId.GetByteLength(algorithm);
        _data = new IndexData(path);
        try
        {
            _isVersion1 = _data.ReadUInt32(0) != Signature;
            if (!_isVersion1 && _data.ReadUInt32(4) != 2)
            {
                throw new GitInvalidDataException($"The version of the pack index '{path}' is unknown.");
            }

            // Version 1 has no header, and each ID follows its offset.
            _ids = _isVersion1
                ? new SortedIds(_data, algorithm, 0, SortedIds.FanOutLength + sizeof(uint), sizeof(uint) + _idLength)
                : new SortedIds(_data, algorithm, HeaderLength, HeaderLength + SortedIds.FanOutLength, _idLength);

            // The checksums of the pack and of the index are at the end.
            var length = _isVersion1
                ? SortedIds.FanOutLength + (Count * (sizeof(uint) + _idLength)) + (2 * _idLength)
                : LargeOffsetsStart + (2 * _idLength);
            var maxLength = _isVersion1 ? length : length + (Math.Max(Count - 1, 0) * sizeof(ulong));
            if (_data.Length < length || _data.Length > maxLength)
            {
                throw _data.CreateCorrupted();
            }

            PackChecksum = _data.ReadId(_data.Length - (2 * _idLength), algorithm);
        }
        catch
        {
            _data.Dispose();
            throw;
        }
    }

    public long Count => _ids.Count;

    /// <summary>The checksum at the end of the pack to which the index belongs.</summary>
    public ObjectId PackChecksum { get; }

    private long OffsetsStart => HeaderLength + SortedIds.FanOutLength + (Count * (_idLength + sizeof(uint)));

    private long LargeOffsetsStart => OffsetsStart + (Count * sizeof(uint));

    /// <summary>The position of an object in the pack, or null if it is not there.</summary>
    /// <exception cref="GitInvalidDataException">The index is corrupted.</exception>
    public long? FindOffset(ObjectId id)
    {
        if (_ids.Find(id) is not { } position)
        {
            return null;
        }

        if (_isVersion1)
        {
            return _data.ReadUInt32(SortedIds.FanOutLength + (position * (sizeof(uint) + _idLength)));
        }

        var offset = _data.ReadUInt32(OffsetsStart + (position * sizeof(uint)));
        if ((offset & LargeOffset) == 0)
        {
            return offset;
        }

        var place = LargeOffsetsStart + ((offset & ~LargeOffset) * (long)sizeof(ulong));
        return place <= _data.Length - (2 * _idLength) - sizeof(ulong) && _data.ReadUInt64(place) is <= long.MaxValue and var large
            ? (long)large
            : throw _data.CreateCorrupted();
    }

    public void Dispose() => _data.Dispose();
}
