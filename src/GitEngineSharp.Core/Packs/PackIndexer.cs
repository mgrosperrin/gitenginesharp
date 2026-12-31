using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using GitEngineSharp.Hashing;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Packs;

/// <summary>Gives an object that the receiver of a pack already has, or null if it does not have it.</summary>
internal delegate ValueTask<PackObject?> ExternalObjectReader(ObjectId id, CancellationToken cancellationToken);

/// <summary>
/// Receives a pack, checks it entirely and computes the ID of every object. This happens in two passes: the pack is stored
/// while the complete objects are identified, then the deltas are applied, starting from their bases.
/// </summary>
internal sealed class PackIndexer : IDisposable
{
    public const int HeaderLength = 12;

    private const int None = -1;

    private readonly PipeReader _reader;
    private readonly IPackStorage _storage;
    private readonly GitHashAlgorithm _algorithm;
    private readonly PackLimits _limits;
    private readonly Inflater _inflater = new();
    private readonly ObjectHasher _hasher;

    // In the order of the pack, so sorted by offset.
    private readonly List<Entry> _entries = [];

    // The deltas that wait for an object of a given ID: the first one, which gives access to the others.
    private readonly Dictionary<ObjectId, int> _waiting = [];

    private long _totalLength;
    private long _heldLength;
    private int _resolvedCount;
    private int _rank;

    private PackIndexer(PipeReader reader, IPackStorage storage, GitHashAlgorithm algorithm, PackLimits limits)
    {
        _reader = reader;
        _storage = storage;
        _algorithm = algorithm;
        _limits = limits;
        _hasher = new ObjectHasher(algorithm);
    }

    /// <summary>Reads a pack up to its end, and not beyond.</summary>
    /// <param name="reader">The pack.</param>
    /// <param name="storage">Where to store it. Empty. Its content is only usable if the method succeeds.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <param name="findExternal">
    /// Gives the bases that are not in the pack ("thin" pack), or null to refuse such a pack. They are added to the stored
    /// pack, which can then be used alone.
    /// </param>
    /// <param name="limits">What the pack may cost.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The objects, in the order of the pack, and the checksum of the stored pack.</returns>
    /// <exception cref="GitInvalidDataException">The pack is malformed or incomplete, or exceeds a limit.</exception>
    /// <exception cref="GitHashCollisionException">An object is part of a SHA-1 collision attack.</exception>
    public static async ValueTask<(IReadOnlyList<PackEntry> Entries, ObjectId Checksum)> ReadAsync(
        PipeReader reader,
        IPackStorage storage,
        GitHashAlgorithm algorithm,
        ExternalObjectReader? findExternal,
        PackLimits limits,
        CancellationToken cancellationToken)
    {
        using var indexer = new PackIndexer(reader, storage, algorithm, limits);
        var checksum = await indexer.StoreAsync(cancellationToken).ConfigureAwait(false);
        indexer.LinkDeltas();
        for (var i = 0; i < indexer._entries.Count; i++)
        {
            indexer.ResolveFrom(i, cancellationToken);
        }

        if (indexer._resolvedCount < indexer._entries.Count)
        {
            checksum = await indexer.AddExternalBasesAsync(findExternal, checksum.ByteLength, cancellationToken).ConfigureAwait(false);
        }

        return ([.. indexer._entries.Select(e => new PackEntry(e.Id, e.Offset, e.Crc, e.Type, e.Rank))], checksum);
    }

    public void Dispose()
    {
        _inflater.Dispose();
        _hasher.Dispose();
    }

    /// <summary>First pass.</summary>
    private async ValueTask<ObjectId> StoreAsync(CancellationToken cancellationToken)
    {
        using var input = new PackInput(_reader, _storage, _algorithm, _limits.MaxPackLength);
        var header = new byte[HeaderLength];
        await input.ReadAsync(header, cancellationToken).ConfigureAwait(false);
        var version = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        if (!header.AsSpan().StartsWith("PACK"u8) || version is not (2 or 3))
        {
            throw new GitInvalidDataException("The data are not a pack, or its version is unknown.");
        }

        // The number of objects is not used to reserve memory: nothing proves it yet.
        for (var remaining = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)); remaining > 0; remaining--)
        {
            input.RestartCrc();
            await StoreEntryAsync(input, cancellationToken).ConfigureAwait(false);
            CollectionsMarshal.AsSpan(_entries)[^1].Crc = input.RestartCrc();
        }

        return await input.ReadChecksumAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask StoreEntryAsync(PackInput input, CancellationToken cancellationToken)
    {
        var entry = new Entry { Offset = input.Position, Base = None, FirstChild = None, NextSibling = None };
        var header = await input.ReadHeaderAsync(cancellationToken).ConfigureAwait(false);
        entry.Kind = header.Kind;
        entry.Length = header.Length;
        entry.HeaderLength = (byte)(input.Position - entry.Offset);
        if (header.Kind == PackEntryKind.OffsetDelta)
        {
            entry.Base = FindEntry(PackReader.GetBaseOffset(entry.Offset, header.BaseDistance));
        }
        else if (header.Kind == PackEntryKind.ReferenceDelta)
        {
            entry.Id = header.BaseId;
        }
        else
        {
            AddToTotal(header.Length);
            ObjectHeader.Append(_hasher, (GitObjectType)header.Kind, header.Length);
        }

        _inflater.Start(header.Length);
        for (var isDone = false; !isDone;)
        {
            await input.FillAsync(cancellationToken).ConfigureAwait(false);
            isDone = _inflater.Continue(input.Available, out var consumed, out var data);
            input.Advance(consumed);
            if (!header.IsDelta)
            {
                _hasher.Append(data);
            }
        }

        if (!header.IsDelta)
        {
            entry.Id = _hasher.Finish();
            entry.Type = (GitObjectType)header.Kind;
            _hasher.Reset();
        }

        _entries.Add(entry);
    }

    private int FindEntry(long offset)
    {
        var (low, high) = (0, _entries.Count - 1);
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var found = _entries[middle].Offset;
            if (found == offset)
            {
                return middle;
            }

            (low, high) = found < offset ? (middle + 1, high) : (low, middle - 1);
        }

        throw new GitInvalidDataException("The base of a delta is not an object of the pack.");
    }

    /// <summary>Makes it possible to go from each base to its deltas.</summary>
    private void LinkDeltas()
    {
        // From the end, so that the weight of a delta is complete before it is added to that of its base.
        var entries = CollectionsMarshal.AsSpan(_entries);
        for (var i = entries.Length - 1; i >= 0; i--)
        {
            ref var entry = ref entries[i];
            entry.Weight++;
            if (entry.Kind == PackEntryKind.OffsetDelta)
            {
                ref var source = ref entries[entry.Base];
                (entry.NextSibling, source.FirstChild) = (source.FirstChild, i);
                source.Weight += entry.Weight;
            }
            else if (entry.Kind == PackEntryKind.ReferenceDelta)
            {
                entry.NextSibling = _waiting.TryGetValue(entry.Id, out var first) ? first : None;
                _waiting[entry.Id] = i;
            }
        }
    }

    /// <summary>Second pass: rebuilds all that depends on a complete object, without recursion.</summary>
    private void ResolveFrom(int index, CancellationToken cancellationToken)
    {
        if (IsDelta(_entries[index]))
        {
            return;
        }

        _resolvedCount++;
        if (TakeDeltas(index) is { } deltas)
        {
            Resolve(new Source(index, 0, deltas), cancellationToken);
        }
    }

    /// <remarks>
    /// The delta on which most others depend is applied last. Its base is then no longer needed, so that few contents are held
    /// even if the chain is long. This weight is not known for deltas by ID. If too much is held, the oldest contents
    /// are dropped, and rebuilt when their turn comes.
    /// </remarks>
    private void Resolve(Source root, CancellationToken cancellationToken)
    {
        var type = (GitObjectType)_entries[root.Index].Kind;
        var sources = new List<Source> { root };
        while (sources.Count > 0)
        {
            var source = sources[^1];
            var content = source.Content ?? Rebuild(sources, cancellationToken);
            var index = source.Deltas.Pop();
            if (source.Deltas.Count == 0)
            {
                sources.RemoveAt(sources.Count - 1);
                Drop(source);
            }

            content = Apply(index, content, cancellationToken);
            var entry = _entries[index];
            entry.Id = ObjectHeader.ComputeId(type, content, _algorithm);
            entry.Base = source.Index;
            entry.Type = type;
            entry.Rank = ++_rank;
            _entries[index] = entry;
            _resolvedCount++;
            if (TakeDeltas(index) is not { } deltas)
            {
                continue;
            }

            if (source.Depth + 1 == PackLimits.MaxDepth)
            {
                throw new GitInvalidDataException("The pack contains a chain of deltas that is too long.");
            }

            sources.Add(new Source(index, source.Depth + 1, deltas));
            Hold(sources, sources.Count - 1, content);
        }
    }

    /// <summary>Rebuilds the content of the last source from the closest one that is still held, or from the complete object.</summary>
    private byte[] Rebuild(List<Source> sources, CancellationToken cancellationToken)
    {
        // The bases of a source are not all in the list: those that have no delta left are not there any more.
        var missing = new Stack<(int Index, int Position)>();
        var position = sources.Count - 1;
        var index = sources[position].Index;
        byte[]? content;
        while (true)
        {
            var isSource = position >= 0 && sources[position].Index == index;
            content = isSource ? sources[position].Content : null;
            if (content is not null)
            {
                break;
            }

            missing.Push((index, isSource ? position-- : None));
            if (!IsDelta(_entries[index]))
            {
                break;
            }

            index = _entries[index].Base;
        }

        while (missing.TryPop(out var next))
        {
            content = content is null ? ReadComplete(next.Index, cancellationToken) : Apply(next.Index, content, cancellationToken);
            if (next.Position != None)
            {
                Hold(sources, next.Position, content);
            }
        }

        return content!;
    }

    private byte[] ReadComplete(int index, CancellationToken cancellationToken)
    {
        var entry = _entries[index];
        AddToTotal(entry.Length);
        return _inflater.Read(_storage, entry.Offset + entry.HeaderLength, entry.Length, _limits.MaxContentLength, cancellationToken);
    }

    private byte[] Apply(int index, byte[] source, CancellationToken cancellationToken)
    {
        var entry = _entries[index];
        var delta = _inflater.Read(
            _storage, entry.Offset + entry.HeaderLength, entry.Length, _limits.MaxContentLength, cancellationToken);
        var content = Delta.Apply(source, delta, _limits.MaxContentLength);
        AddToTotal(content.Length);
        return content;
    }

    /// <summary>Keeps the content of a source, instead of those that will be needed later.</summary>
    private void Hold(List<Source> sources, int position, byte[] content)
    {
        sources[position].Content = content;
        _heldLength += content.Length;
        for (var i = 0; i < position && _heldLength > _limits.MaxHeldLength; i++)
        {
            Drop(sources[i]);
        }
    }

    private void Drop(Source source)
    {
        _heldLength -= source.Content?.Length ?? 0;
        source.Content = null;
    }

    private static bool IsDelta(in Entry entry) => entry.Kind is PackEntryKind.OffsetDelta or PackEntryKind.ReferenceDelta;

    /// <summary>Returns the deltas that can be applied now that an object is known, the one with the most weight at the bottom.</summary>
    private Stack<int>? TakeDeltas(int index)
    {
        var entry = _entries[index];

        // Removed, so that an object present several times does not cause the same work each time.
        var waiting = _waiting.Remove(entry.Id, out var firstWaiting) ? firstWaiting : None;
        if (entry.FirstChild == None && waiting == None)
        {
            return null;
        }

        var deltas = new List<int>();
        foreach (var first in new[] { entry.FirstChild, waiting })
        {
            for (var i = first; i != None; i = _entries[i].NextSibling)
            {
                deltas.Add(i);
                if (_entries[i].Weight > _entries[deltas[0]].Weight)
                {
                    (deltas[0], deltas[^1]) = (deltas[^1], deltas[0]);
                }
            }
        }

        return new Stack<int>(deltas);
    }

    /// <summary>Completes a pack whose bases are elsewhere, and returns its new checksum.</summary>
    private async ValueTask<ObjectId> AddExternalBasesAsync(
        ExternalObjectReader? findExternal, int checksumLength, CancellationToken cancellationToken)
    {
        _storage.Truncate(_storage.Length - checksumLength);

        // Applying some deltas can reveal the base of others, so each ID is looked for again before it is requested.
        foreach (var id in _waiting.Keys.ToList())
        {
            if (!_waiting.ContainsKey(id))
            {
                continue;
            }

            if (findExternal is not null && await findExternal(id, cancellationToken).ConfigureAwait(false) is { } found)
            {
                // A corrupted object of the repository must not corrupt others.
                if (ObjectHeader.ComputeId(found.Type, found.Content.Span, _algorithm) != id)
                {
                    throw new GitInvalidDataException($"The content of object {id} of the repository is corrupted.");
                }

                AddEntry(id, found);
                Resolve(new Source(_entries.Count - 1, 0, TakeDeltas(_entries.Count - 1)!), cancellationToken);
            }
        }

        if (_resolvedCount < _entries.Count)
        {
            throw new GitInvalidDataException($"The base {_waiting.Keys.First()} of a delta is missing.");
        }

        var count = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(count, (uint)_entries.Count);
        _storage.Overwrite(HeaderLength - count.Length, count);
        return AppendChecksum(cancellationToken);
    }

    private void AddEntry(ObjectId id, PackObject value)
    {
        var entry = new Entry
        {
            Id = id,
            Offset = _storage.Length,
            Kind = (PackEntryKind)value.Type,
            Type = value.Type,
            Length = value.Content.Length,
            Base = None,
            FirstChild = None,
            NextSibling = None,
        };
        var output = new PackEntryOutput(_storage);
        Span<byte> header = stackalloc byte[PackEntryHeader.MaxLength];
        entry.HeaderLength = (byte)PackEntryHeader.Write(header, value.Type, entry.Length);
        output.Write(header[..entry.HeaderLength]);
        using (var compressor = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            compressor.Write(value.Content.Span);
        }

        entry.Crc = output.Crc;
        _entries.Add(entry);
        _resolvedCount++;
    }

    private ObjectId AppendChecksum(CancellationToken cancellationToken)
    {
        using var checksum = FastHash.Create(_algorithm);
        var buffer = new byte[64 * 1024];
        for (var offset = 0L; offset < _storage.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = _storage.Read(offset, buffer);
            checksum.AppendData(buffer.AsSpan(0, length));
            offset += length;
        }

        var result = FastHash.Finish(checksum);
        var bytes = buffer.AsSpan(0, result.ByteLength);
        result.CopyTo(bytes);
        _storage.Append(bytes);
        return result;
    }

    private void AddToTotal(long length)
    {
        if (length > _limits.MaxTotalLength - _totalLength)
        {
            throw new GitInvalidDataException($"The objects of the pack exceed the limit of {_limits.MaxTotalLength} bytes.");
        }

        _totalLength += length;
    }

    /// <summary>What is known of an object. <see cref="Id"/> is that of the base until a delta by ID is applied.</summary>
    private struct Entry
    {
        public ObjectId Id;
        public long Offset;
        public long Length;
        public uint Crc;
        public PackEntryKind Kind;
        public GitObjectType Type;
        public byte HeaderLength;
        // The base, known from the start for a delta by position, and once applied for a delta by ID.
        public int Base;
        public int FirstChild;
        public int NextSibling;
        public int Weight;

        // Zero for a complete object, which depends on no other.
        public int Rank;
    }

    /// <summary>An object with the deltas that remain to be applied to it.</summary>
    private sealed class Source(int index, int depth, Stack<int> deltas)
    {
        public int Index { get; } = index;

        public int Depth { get; } = depth;

        public Stack<int> Deltas { get; } = deltas;

        /// <summary>The content, or null if it must be rebuilt.</summary>
        public byte[]? Content { get; set; }
    }

    /// <summary>Adds to the pack, and computes the CRC of what is added.</summary>
    private sealed class PackEntryOutput(IPackStorage storage) : Stream
    {
        public uint Crc { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Crc = Crc32.Append(Crc, buffer);
            storage.Append(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
