using System.Buffers.Binary;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Staging;

/// <summary>Reads the format of the index, versions 2 to 4.</summary>
internal sealed class IndexReader
{
    private const string NoSplitAdvice = "'git update-index --no-split-index' stores the index in a single file.";
    private const string NoSparseAdvice = "'git sparse-checkout reapply --no-sparse-index' expands the index.";

    private readonly byte[] _content;
    private readonly GitHashAlgorithm _algorithm;
    private readonly int _idLength;
    private readonly int _version;

    /// <summary>The position of the checksum.</summary>
    private readonly int _end;

    private int _position = IndexFormat.HeaderLength;

    private IndexReader(byte[] content, GitHashAlgorithm algorithm)
    {
        _content = content;
        _algorithm = algorithm;
        _idLength = ObjectId.GetByteLength(algorithm);
        _end = content.Length - _idLength;
        if (_end < IndexFormat.HeaderLength || !content.AsSpan().StartsWith(IndexFormat.Signature))
        {
            throw new GitInvalidDataException("The file is not an index.");
        }

        _version = BinaryPrimitives.ReadInt32BigEndian(content.AsSpan(4));
        if (_version is < IndexFormat.MinVersion or > IndexFormat.CompressedVersion)
        {
            throw new GitInvalidDataException($"The version {_version} of the index is unknown.");
        }
    }

    /// <summary>Reads an index.</summary>
    /// <param name="content">The whole file. It must not change afterwards: the paths refer to it.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <param name="modificationTime">When the file was written.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitInvalidDataException">The content is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The index is split or sparse, or requires an unknown extension.</exception>
    public static StagingIndex Read(byte[] content, GitHashAlgorithm algorithm, DateTime modificationTime, CancellationToken cancellationToken) =>
        new IndexReader(content, algorithm).Read(modificationTime, cancellationToken);

    private StagingIndex Read(DateTime modificationTime, CancellationToken cancellationToken)
    {
        var checksum = new ObjectId(_content.AsSpan(_end));
        CheckContent(checksum);

        // The entries are only checked after the extensions, which can change what they mean.
        var entries = ReadEntries(cancellationToken);
        CacheTree? cacheTree = null;
        ResolveUndo? resolveUndo = null;
        var hasOtherCaches = false;
        while (_position < _end)
        {
            var (name, data) = ReadExtension();
            if (name.SequenceEqual(IndexFormat.CacheTree))
            {
                cacheTree = CacheTree.Read(data, _algorithm);
            }
            else if (name.SequenceEqual(IndexFormat.ResolveUndo))
            {
                resolveUndo = ResolveUndo.Read(data, _algorithm);
            }
            else
            {
                CheckIgnored(name);

                // Those are only tables of positions, which Git writes in any large index.
                hasOtherCaches |= !name.SequenceEqual("EOIE"u8) && !name.SequenceEqual("IEOT"u8);
            }
        }

        if (entries.Exists(e => e.Mode == GitFileMode.Directory))
        {
            throw new GitFeatureNotSupportedException(GitFeature.SparseIndex, "a directory in the index", NoSparseAdvice);
        }

        IndexEntryRules.Check(entries, cancellationToken);
        return new StagingIndex(_algorithm, entries)
        {
            Version = _version,
            Fingerprint = new IndexFingerprint(checksum, _content.Length, modificationTime),
            CacheTree = cacheTree?.Matches(entries) == true ? cacheTree : null,
            ResolveUndo = resolveUndo,
            HasOtherCaches = hasOtherCaches,
        };
    }

    /// <summary>
    /// Checks an extension that is not read. Those that Git can do without are ignored, and lost if the index is changed: caches about the
    /// working tree would otherwise become wrong.
    /// </summary>
    private static void CheckIgnored(ReadOnlySpan<byte> name)
    {
        if (name.SequenceEqual("link"u8))
        {
            throw new GitFeatureNotSupportedException(GitFeature.SplitIndex, "the extension 'link' of the index", NoSplitAdvice);
        }

        if (name.SequenceEqual("sdir"u8))
        {
            throw new GitFeatureNotSupportedException(GitFeature.SparseIndex, "the extension 'sdir' of the index", NoSparseAdvice);
        }

        if (name[0] is < (byte)'A' or > (byte)'Z')
        {
            throw new GitFeatureNotSupportedException(
                GitFeature.RepositoryFormat, $"the unknown extension '{new GitPath(name.ToArray())}' of the index", "Another program made this extension mandatory.");
        }
    }

    private static GitInvalidDataException CreateTruncated() => new("The index is truncated.");

    private void CheckContent(ObjectId checksum)
    {
        // With "index.skipHash", Git writes zeros.
        if (checksum.IsNull)
        {
            return;
        }

        using var hash = FastHash.Create(_algorithm);
        hash.AppendData(_content, 0, _end);
        if (FastHash.Finish(hash) != checksum)
        {
            throw new GitInvalidDataException("The index is corrupted: its content does not match its checksum.");
        }
    }

    private List<IndexEntry> ReadEntries(CancellationToken cancellationToken)
    {
        // The number is only believed as far as the size of the file allows it.
        var count = BinaryPrimitives.ReadUInt32BigEndian(_content.AsSpan(8));
        var fixedLength = IndexFormat.PropertiesLength + _idLength + sizeof(ushort);
        if (count > (_end - _position) / fixedLength)
        {
            throw CreateTruncated();
        }

        var entries = new List<IndexEntry>((int)count);
        var paths = new PathDecompressor(_content.Length);
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(ReadEntry(paths));
        }

        return entries;
    }

    private IndexEntry ReadEntry(PathDecompressor paths)
    {
        var start = _position;
        var properties = Take(IndexFormat.PropertiesLength);
        var stamp = new FileStamp
        {
            ChangeSeconds = BinaryPrimitives.ReadUInt32BigEndian(properties),
            ChangeNanoseconds = BinaryPrimitives.ReadUInt32BigEndian(properties[4..]),
            ModificationSeconds = BinaryPrimitives.ReadUInt32BigEndian(properties[8..]),
            ModificationNanoseconds = BinaryPrimitives.ReadUInt32BigEndian(properties[12..]),
            Device = BinaryPrimitives.ReadUInt32BigEndian(properties[16..]),
            Inode = BinaryPrimitives.ReadUInt32BigEndian(properties[20..]),
            UserId = BinaryPrimitives.ReadUInt32BigEndian(properties[28..]),
            GroupId = BinaryPrimitives.ReadUInt32BigEndian(properties[32..]),
            Size = BinaryPrimitives.ReadUInt32BigEndian(properties[36..]),
        };
        var mode = (GitFileMode)BinaryPrimitives.ReadInt32BigEndian(properties[24..]);
        var id = new ObjectId(Take(_idLength));
        var flags = ReadFlags();
        var path = ReadPath(paths, (int)(flags & IndexFlags.LengthMask));
        if (_version != IndexFormat.CompressedVersion)
        {
            _position = start;
            Take(IndexFormat.GetPaddedLength(GetPathOffset(flags) + path.Length));
        }

        return new IndexEntry(new GitPath(path), mode, id)
        {
            Stage = (int)(flags & IndexFlags.StageMask) >> IndexFormat.StageShift,
            Stamp = stamp,
            IsStampVerified = false,
            IsAssumedValid = flags.HasFlag(IndexFlags.AssumeValid),
            IsSkippedInWorkTree = flags.HasFlag(IndexFlags.SkipWorkTree),
            IsIntentToAdd = flags.HasFlag(IndexFlags.IntentToAdd),
        };
    }

    private int GetPathOffset(IndexFlags flags) =>
        IndexFormat.PropertiesLength + _idLength + (flags.HasFlag(IndexFlags.Extended) ? 2 : 1) * sizeof(ushort);

    private IndexFlags ReadFlags()
    {
        var flags = (IndexFlags)BinaryPrimitives.ReadUInt16BigEndian(Take(sizeof(ushort)));
        if (!flags.HasFlag(IndexFlags.Extended))
        {
            return flags;
        }

        var extended = (IndexFlags)((uint)BinaryPrimitives.ReadUInt16BigEndian(Take(sizeof(ushort))) << 16);
        return _version >= IndexFormat.ExtendedVersion && (extended & ~(IndexFlags.IntentToAdd | IndexFlags.SkipWorkTree)) == 0
            ? flags | extended
            : throw new GitInvalidDataException("The index contains an entry with unknown flags.");
    }

    private ReadOnlyMemory<byte> ReadPath(PathDecompressor paths, int announcedLength)
    {
        var removedLength = _version == IndexFormat.CompressedVersion ? ReadVariableLength() : 0;
        var length = _content.AsSpan(_position, _end - _position).IndexOf((byte)0);
        if (length < 0)
        {
            throw CreateTruncated();
        }

        ReadOnlyMemory<byte> path = _content.AsMemory(_position, length);
        _position += length + 1;
        if (_version == IndexFormat.CompressedVersion)
        {
            path = paths.Add(removedLength, path.Span);
        }

        return Math.Min(path.Length, (int)IndexFlags.LengthMask) == announcedLength
            ? path
            : throw new GitInvalidDataException("The index contains a path whose size is wrong.");
    }

    /// <summary>Reads a number: 7 bits per byte, highest first. Each continuation adds one, so that every number has a single form.</summary>
    private int ReadVariableLength()
    {
        var value = 0;
        while (true)
        {
            var current = Take(1)[0];
            value = (value << 7) | (current & 0x7F);
            if ((current & 0x80) == 0)
            {
                return value;
            }

            value++;
            if (value > IndexEntryRules.MaxPathLength)
            {
                throw new GitInvalidDataException("The index contains a path that is too long.");
            }
        }
    }

    private (byte[] Name, ReadOnlyMemory<byte> Data) ReadExtension()
    {
        var header = Take(IndexFormat.ExtensionHeaderLength);
        var length = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        var start = _position;
        Take(length <= int.MaxValue ? (int)length : throw CreateTruncated());
        return (header[..4].ToArray(), _content.AsMemory(start, (int)length));
    }

    private ReadOnlySpan<byte> Take(int length)
    {
        if (length > _end - _position)
        {
            throw CreateTruncated();
        }

        var result = _content.AsSpan(_position, length);
        _position += length;
        return result;
    }
}
