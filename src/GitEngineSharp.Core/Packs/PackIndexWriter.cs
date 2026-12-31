using System.Buffers.Binary;
using System.Security.Cryptography;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Packs;

/// <summary>Writes the files that go with a pack: its index, and the reverse index, which gives the objects in the order of the pack.</summary>
internal static class PackIndexWriter
{
    private const int FirstByteCount = 256;

    /// <summary>Writes an index, in version 2.</summary>
    /// <param name="output">Where to write.</param>
    /// <param name="entries">The objects of the pack, in any order.</param>
    /// <param name="packChecksum">The checksum at the end of the pack.</param>
    public static void WriteIndex(Stream output, IReadOnlyList<PackEntry> entries, ObjectId packChecksum)
    {
        using var writer = new Writer(output, packChecksum.Algorithm);
        var sorted = Sort(entries);
        writer.Write(PackIndex.Signature);
        writer.Write(2);
        for (var (first, count) = (0, 0); first < FirstByteCount; first++)
        {
            while (count < sorted.Length && GetFirstByte(sorted[count].Id) == first)
            {
                count++;
            }

            writer.Write((uint)count);
        }

        foreach (var entry in sorted)
        {
            writer.Write(entry.Id);
        }

        foreach (var entry in sorted)
        {
            writer.Write(entry.Crc);
        }

        var largeOffsets = new List<long>();
        foreach (var entry in sorted)
        {
            if (entry.Offset < PackIndex.LargeOffset)
            {
                writer.Write((uint)entry.Offset);
            }
            else
            {
                writer.Write(PackIndex.LargeOffset | (uint)largeOffsets.Count);
                largeOffsets.Add(entry.Offset);
            }
        }

        foreach (var offset in largeOffsets)
        {
            writer.Write((uint)(offset >> 32));
            writer.Write((uint)offset);
        }

        writer.Write(packChecksum);
        writer.Finish();
    }

    /// <summary>Writes a reverse index: the positions of the objects in the index, in the order of the pack.</summary>
    /// <param name="output">Where to write.</param>
    /// <param name="entries">The objects of the pack, in any order.</param>
    /// <param name="packChecksum">The checksum at the end of the pack.</param>
    public static void WriteReverseIndex(Stream output, IReadOnlyList<PackEntry> entries, ObjectId packChecksum)
    {
        using var writer = new Writer(output, packChecksum.Algorithm);
        var positions = new uint[entries.Count];
        for (var i = 0; i < positions.Length; i++)
        {
            positions[i] = (uint)i;
        }

        Array.Sort(Sort(entries).Select(e => e.Offset).ToArray(), positions);
        writer.Write("RIDX"u8);
        writer.Write(1);
        writer.Write(packChecksum.Algorithm == GitHashAlgorithm.Sha1 ? 1u : 2u);
        foreach (var position in positions)
        {
            writer.Write(position);
        }

        writer.Write(packChecksum);
        writer.Finish();
    }

    private static PackEntry[] Sort(IReadOnlyList<PackEntry> entries)
    {
        // A pack can have several copies of an object.
        var sorted = entries.ToArray();
        Array.Sort(sorted, (x, y) => x.Id.CompareTo(y.Id) is var order and not 0 ? order : x.Offset.CompareTo(y.Offset));
        return sorted;
    }

    private static byte GetFirstByte(ObjectId id)
    {
        Span<byte> bytes = stackalloc byte[ObjectId.MaxByteLength];
        id.CopyTo(bytes);
        return bytes[0];
    }

    /// <summary>Writes numbers and IDs, then their checksum.</summary>
    private sealed class Writer(Stream output, GitHashAlgorithm algorithm) : IDisposable
    {
        private readonly IncrementalHash _hash = FastHash.Create(algorithm);
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _length;

        public void Write(uint value)
        {
            Span<byte> bytes = stackalloc byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            Write(bytes);
        }

        public void Write(ObjectId id)
        {
            Span<byte> bytes = stackalloc byte[id.ByteLength];
            id.CopyTo(bytes);
            Write(bytes);
        }

        public void Write(ReadOnlySpan<byte> data)
        {
            if (data.Length > _buffer.Length - _length)
            {
                Flush();
            }

            data.CopyTo(_buffer.AsSpan(_length));
            _length += data.Length;
        }

        public void Finish()
        {
            Flush();
            Write(FastHash.Finish(_hash));
            output.Write(_buffer, 0, _length);
        }

        public void Dispose() => _hash.Dispose();

        private void Flush()
        {
            _hash.AppendData(_buffer, 0, _length);
            output.Write(_buffer, 0, _length);
            _length = 0;
        }
    }
}
