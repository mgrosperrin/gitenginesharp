using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Core.Tests.Packs;

/// <summary>Writes packs that Git would not write, valid or not.</summary>
internal sealed class PackBuilder
{
    private readonly ArrayBufferWriter<byte> _entries = new();

    public uint Count { get; set; }

    public long Position => PackIndexer.HeaderLength + _entries.WrittenCount;

    /// <summary>Adds an object, and returns its position.</summary>
    public long Add(GitObjectType type, ReadOnlySpan<byte> content, long? announcedLength = null)
    {
        var position = Start((int)type, announcedLength ?? content.Length);
        Compress(content);
        return position;
    }

    public long AddDelta(long baseOffset, ReadOnlySpan<byte> delta)
    {
        var position = Start((int)PackEntryKind.OffsetDelta, delta.Length);
        var distance = position - baseOffset;
        var bytes = new Stack<byte>([(byte)(distance & 0x7F)]);
        while ((distance >>= 7) > 0)
        {
            distance--;
            bytes.Push((byte)(0x80 | (distance & 0x7F)));
        }

        _entries.Write(bytes.ToArray());
        Compress(delta);
        return position;
    }

    public long AddDelta(ObjectId baseId, ReadOnlySpan<byte> delta)
    {
        var position = Start((int)PackEntryKind.ReferenceDelta, delta.Length);
        baseId.CopyTo(_entries.GetSpan(baseId.ByteLength));
        _entries.Advance(baseId.ByteLength);
        Compress(delta);
        return position;
    }

    public byte[] Build()
    {
        var header = new byte[PackIndexer.HeaderLength];
        "PACK"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), Count);
        return AddChecksum([.. header, .. _entries.WrittenSpan]);
    }

    public static byte[] AddChecksum(byte[] pack)
    {
#pragma warning disable CA5350 // The format of packs requires SHA-1.
        return [.. pack, .. SHA1.HashData(pack)];
#pragma warning restore CA5350
    }

    /// <summary>A delta that copies its base, then adds some bytes (127 at most).</summary>
    public static byte[] CreateAppendingDelta(int baseLength, ReadOnlySpan<byte> added)
    {
        var delta = new List<byte>();
        WriteLength(delta, baseLength);
        WriteLength(delta, baseLength + added.Length);
        for (var offset = 0; offset < baseLength;)
        {
            var length = Math.Min(0xFFFFFF, baseLength - offset);
            delta.AddRange([0xFF, (byte)offset, (byte)(offset >> 8), (byte)(offset >> 16), (byte)(offset >> 24)]);
            delta.AddRange([(byte)length, (byte)(length >> 8), (byte)(length >> 16)]);
            offset += length;
        }

        delta.Add((byte)added.Length);
        delta.AddRange(added);
        return [.. delta];
    }

    public static void WriteLength(List<byte> delta, long length)
    {
        for (; length > 0x7F; length >>= 7)
        {
            delta.Add((byte)(0x80 | (length & 0x7F)));
        }

        delta.Add((byte)length);
    }

    private long Start(int kind, long length)
    {
        var position = Position;
        Count++;
        var header = _entries.GetSpan(PackEntryHeader.MaxLength);
        _entries.Advance(PackEntryHeader.Write(header, (GitObjectType)kind, length));
        return position;
    }

    private void Compress(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using (var compressor = new ZLibStream(output, CompressionLevel.Fastest))
        {
            compressor.Write(data);
        }

        _entries.Write(output.ToArray());
    }
}
