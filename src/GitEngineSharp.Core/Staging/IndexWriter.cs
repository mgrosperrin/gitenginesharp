using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Staging;

/// <summary>Writes the format of the index, versions 2 to 4.</summary>
internal sealed class IndexWriter
{
    private const int BufferLength = 64 * 1024;

    private readonly Stream _stream;
    private readonly int _version;
    private readonly IncrementalHash? _hash;
    private readonly ArrayBufferWriter<byte> _buffer = new(BufferLength);

    private IndexWriter(Stream stream, int version, IncrementalHash? hash)
    {
        _stream = stream;
        _version = version;
        _hash = hash;
    }

    /// <summary>Writes an index.</summary>
    /// <param name="stream">Where to write.</param>
    /// <param name="index">The content.</param>
    /// <param name="version">The version. Like Git, 2 and 3 are equivalent: the simplest sufficient one is used.</param>
    /// <param name="skipsHash">Whether to write zeros instead of the checksum.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitInvalidDataException">An entry has no ID.</exception>
    public static void Write(Stream stream, StagingIndex index, int version, bool skipsHash, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, IndexFormat.MinVersion);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(version, IndexFormat.CompressedVersion);
        if (version != IndexFormat.CompressedVersion)
        {
            version = IndexFormat.MinVersion;
            foreach (var entry in index.Entries)
            {
                version = GetExtendedFlags(entry) != IndexFlags.None ? IndexFormat.ExtendedVersion : version;
            }
        }

        using var hash = skipsHash ? null : FastHash.Create(index.Algorithm);
        new IndexWriter(stream, version, hash).Write(index, cancellationToken);
    }

    private static IndexFlags GetExtendedFlags(IndexEntry entry) =>
        (entry.IsIntentToAdd ? IndexFlags.IntentToAdd : IndexFlags.None) | (entry.IsSkippedInWorkTree ? IndexFlags.SkipWorkTree : IndexFlags.None);

    private void Write(StagingIndex index, CancellationToken cancellationToken)
    {
        _buffer.Write(IndexFormat.Signature);
        WriteNumber((uint)_version);
        WriteNumber((uint)index.Entries.Length);
        ReadOnlySpan<byte> previous = [];
        foreach (var entry in index.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteEntry(entry, previous);
            previous = entry.Path.Bytes;
            if (_buffer.WrittenCount >= BufferLength)
            {
                Flush();
            }
        }

        // The other extensions are caches that Git creates again.
        if (index.CacheTree is { } cacheTree)
        {
            WriteExtension(IndexFormat.CacheTree, cacheTree.Write);
        }

        if (index.ResolveUndo is { } resolveUndo)
        {
            WriteExtension(IndexFormat.ResolveUndo, resolveUndo.Write);
        }

        Flush();
        WriteId(_hash is null ? ObjectId.Null(index.Algorithm) : FastHash.Finish(_hash));
        _stream.Write(_buffer.WrittenSpan);
    }

    private void WriteEntry(IndexEntry entry, ReadOnlySpan<byte> previous)
    {
        if (entry.Id.IsNull)
        {
            throw new GitInvalidDataException($"The index contains an entry without an ID: '{UntrustedText.Neutralize(entry.Path.ToString())}'.");
        }

        var start = _buffer.WrittenCount;
        var stamp = entry.Stamp;
        foreach (var number in (ReadOnlySpan<uint>)
            [
                stamp.ChangeSeconds, stamp.ChangeNanoseconds, stamp.ModificationSeconds, stamp.ModificationNanoseconds,
                stamp.Device, stamp.Inode, (uint)entry.Mode, stamp.UserId, stamp.GroupId, stamp.Size,
            ])
        {
            WriteNumber(number);
        }

        WriteId(entry.Id);
        var path = entry.Path.Bytes;
        var flags = (IndexFlags)Math.Min(path.Length, (int)IndexFlags.LengthMask)
            | (IndexFlags)(entry.Stage << IndexFormat.StageShift)
            | (entry.IsAssumedValid ? IndexFlags.AssumeValid : IndexFlags.None);
        var extended = GetExtendedFlags(entry);
        if (extended == IndexFlags.None)
        {
            BinaryPrimitives.WriteUInt16BigEndian(_buffer.GetSpan(sizeof(ushort)), (ushort)flags);
            _buffer.Advance(sizeof(ushort));
        }
        else
        {
            WriteNumber(((uint)(flags | IndexFlags.Extended) << 16) | ((uint)extended >> 16));
        }

        if (_version == IndexFormat.CompressedVersion)
        {
            var common = path.CommonPrefixLength(previous);
            WriteVariableLength(previous.Length - common);
            _buffer.Write(path[common..]);
            _buffer.Write("\0"u8);
            return;
        }

        _buffer.Write(path);
        var length = _buffer.WrittenCount - start;
        var padding = IndexFormat.GetPaddedLength(length) - length;
        _buffer.GetSpan(padding)[..padding].Clear();
        _buffer.Advance(padding);
    }

    private void WriteExtension(ReadOnlySpan<byte> name, Action<ArrayBufferWriter<byte>> write)
    {
        var data = new ArrayBufferWriter<byte>();
        write(data);
        _buffer.Write(name);
        WriteNumber((uint)data.WrittenCount);
        Flush();
        Write(data.WrittenSpan);
    }

    private void WriteNumber(uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(_buffer.GetSpan(sizeof(uint)), value);
        _buffer.Advance(sizeof(uint));
    }

    private void WriteId(ObjectId id)
    {
        id.CopyTo(_buffer.GetSpan(id.ByteLength));
        _buffer.Advance(id.ByteLength);
    }

    /// <summary>Writes a number in the form that <see cref="IndexReader"/> describes.</summary>
    private void WriteVariableLength(int value)
    {
        Span<byte> bytes = stackalloc byte[5];
        var start = bytes.Length - 1;
        bytes[start] = (byte)(value & 0x7F);
        while ((value >>= 7) != 0)
        {
            value--;
            bytes[--start] = (byte)(0x80 | (value & 0x7F));
        }

        _buffer.Write(bytes[start..]);
    }

    private void Flush()
    {
        Write(_buffer.WrittenSpan);
        _buffer.ResetWrittenCount();
    }

    private void Write(ReadOnlySpan<byte> data)
    {
        _hash?.AppendData(data);
        _stream.Write(data);
    }
}
