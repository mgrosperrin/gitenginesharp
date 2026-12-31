namespace GitEngineSharp.Packs;

/// <summary>
/// A table of sorted IDs in an index. Another table, the "fan-out", tells how many IDs start with each byte or a lower one.
/// </summary>
internal sealed class SortedIds
{
    private const int FirstByteCount = 256;

    private readonly IndexData _data;
    private readonly GitHashAlgorithm _algorithm;
    private readonly long _offset;
    private readonly int _step;
    private readonly uint[] _ends = new uint[FirstByteCount];

    /// <param name="data">The index.</param>
    /// <param name="algorithm">The hash algorithm of the IDs.</param>
    /// <param name="fanOutOffset">Where the fan-out table is.</param>
    /// <param name="offset">Where the first ID is.</param>
    /// <param name="step">The distance between two IDs.</param>
    /// <exception cref="GitInvalidDataException">The fan-out table is invalid.</exception>
    public SortedIds(IndexData data, GitHashAlgorithm algorithm, long fanOutOffset, long offset, int step)
    {
        (_data, _algorithm, _offset, _step) = (data, algorithm, offset, step);
        for (var i = 0; i < FirstByteCount; i++)
        {
            _ends[i] = data.ReadUInt32(fanOutOffset + (i * sizeof(uint)));
            if (i > 0 && _ends[i] < _ends[i - 1])
            {
                throw data.CreateCorrupted();
            }
        }
    }

    public const int FanOutLength = FirstByteCount * sizeof(uint);

    public long Count => _ends[^1];

    /// <summary>The position of an ID in the table, or null if it is not there.</summary>
    public long? Find(ObjectId id)
    {
        Span<byte> bytes = stackalloc byte[ObjectId.MaxByteLength];
        id.CopyTo(bytes);
        long start = bytes[0] == 0 ? 0 : _ends[bytes[0] - 1];
        long end = _ends[bytes[0]];
        while (start < end)
        {
            var middle = start + ((end - start) / 2);
            switch (id.CompareTo(_data.ReadId(_offset + (middle * _step), _algorithm)))
            {
                case 0:
                    return middle;
                case < 0:
                    end = middle;
                    break;
                default:
                    start = middle + 1;
                    break;
            }
        }

        return null;
    }
}
