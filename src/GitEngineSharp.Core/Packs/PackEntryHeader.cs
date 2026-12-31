namespace GitEngineSharp.Packs;

/// <summary>How an object is stored in a pack.</summary>
internal enum PackEntryKind
{
    Commit = GitObjectType.Commit,
    Tree = GitObjectType.Tree,
    Blob = GitObjectType.Blob,
    Tag = GitObjectType.Tag,

    /// <summary>A delta whose base is earlier in the pack.</summary>
    OffsetDelta = 6,

    /// <summary>A delta whose base is designated by its ID.</summary>
    ReferenceDelta = 7,
}

/// <summary>What comes before the compressed data of an object.</summary>
/// <param name="Kind">How the object is stored.</param>
/// <param name="Length">The announced size of the data once decompressed. Not reliable until they are.</param>
/// <param name="BaseDistance">For <see cref="PackEntryKind.OffsetDelta"/>, how far before this entry the base starts.</param>
/// <param name="BaseId">For <see cref="PackEntryKind.ReferenceDelta"/>, the ID of the base.</param>
internal readonly record struct PackEntryHeader(PackEntryKind Kind, long Length, long BaseDistance, ObjectId BaseId)
{
    /// <summary>Enough for a size and either a distance or an ID.</summary>
    public const int MaxLength = 10 + ObjectId.MaxByteLength;

    public bool IsDelta => Kind is PackEntryKind.OffsetDelta or PackEntryKind.ReferenceDelta;

    /// <summary>
    /// Writes the header of a complete object: the type and 4 bits of size in the first byte, then 7 bits per byte, lowest first.
    /// </summary>
    /// <returns>The size of the header.</returns>
    public static int Write(Span<byte> destination, GitObjectType type, long length)
    {
        var written = 0;
        var current = ((int)type << 4) | (int)(length & 0x0F);
        length >>= 4;
        while (length != 0)
        {
            destination[written++] = (byte)(current | 0x80);
            current = (int)(length & 0x7F);
            length >>= 7;
        }

        destination[written++] = (byte)current;
        return written;
    }

    /// <summary>Reads a header from the start of some data.</summary>
    /// <returns>The size of the header, or 0 if more data are needed.</returns>
    /// <exception cref="GitInvalidDataException">The header is malformed.</exception>
    public static int Read(ReadOnlySpan<byte> data, GitHashAlgorithm algorithm, out PackEntryHeader header)
    {
        header = default;
        if (data.IsEmpty)
        {
            return 0;
        }

        var kind = (PackEntryKind)((data[0] >> 4) & 7);
        if (!Enum.IsDefined(kind))
        {
            throw new GitInvalidDataException("The pack contains an object of an unknown type.");
        }

        long length = data[0] & 0x0F;
        var position = 1;
        for (var shift = 4; (data[position - 1] & 0x80) != 0; shift += 7)
        {
            if (position == data.Length)
            {
                return 0;
            }

            var bits = (long)(data[position++] & 0x7F);
            if (shift > 62 || bits > long.MaxValue >> shift)
            {
                throw new GitInvalidDataException("The pack contains an object whose size is too large.");
            }

            length |= bits << shift;
        }

        switch (kind)
        {
            case PackEntryKind.OffsetDelta:
                var distance = 0L;
                byte current;
                do
                {
                    if (position == data.Length)
                    {
                        return 0;
                    }

                    current = data[position++];
                    if (distance > long.MaxValue >> 8)
                    {
                        throw new GitInvalidDataException("The pack contains a delta whose base is too far.");
                    }

                    // Each continuation adds one, so that every number has a single form.
                    distance = (distance << 7) | (uint)(current & 0x7F);
                    if ((current & 0x80) != 0)
                    {
                        distance++;
                    }
                }
                while ((current & 0x80) != 0);

                header = new PackEntryHeader(kind, length, distance, default);
                return position;

            case PackEntryKind.ReferenceDelta:
                var idLength = ObjectId.GetByteLength(algorithm);
                if (data.Length - position < idLength)
                {
                    return 0;
                }

                header = new PackEntryHeader(kind, length, 0, new ObjectId(data.Slice(position, idLength)));
                return position + idLength;

            default:
                header = new PackEntryHeader(kind, length, 0, default);
                return position;
        }
    }
}
