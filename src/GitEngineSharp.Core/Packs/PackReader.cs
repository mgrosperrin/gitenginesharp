using System.Collections.Concurrent;

namespace GitEngineSharp.Packs;

/// <summary>Reads objects anywhere in a stored pack. Several threads can use it.</summary>
/// <param name="storage">The pack.</param>
/// <param name="algorithm">The hash algorithm of the repository.</param>
/// <param name="find">
/// Gives the position of an object from its ID, or null if it is not in the pack. If a hostile pack has several copies of an object,
/// some choices can form a cycle, which gives an error.
/// </param>
/// <param name="limits">What an object may cost.</param>
/// <param name="cache">Keeps the bases that were rebuilt, or null.</param>
internal sealed class PackReader(
    IPackStorage storage, GitHashAlgorithm algorithm, Func<ObjectId, long?> find, PackLimits limits, PackCache? cache = null) : IDisposable
{
    // One per thread that reads at the same time.
    private readonly ConcurrentBag<Inflater> _inflaters = [];

    /// <summary>Rebuilds an object, following its deltas without recursion.</summary>
    /// <exception cref="GitInvalidDataException">The pack is corrupted, or the object exceeds a limit.</exception>
    public PackObject Read(long offset, CancellationToken cancellationToken) => Inflate(inflater => Read(offset, inflater, cancellationToken));

    /// <summary>The announced size of an object, without rebuilding it. That of a delta is at the start of its data.</summary>
    /// <exception cref="GitInvalidDataException">The pack is corrupted.</exception>
    public long ReadLength(long offset)
    {
        var (header, dataOffset) = ReadHeader(storage, offset, algorithm);
        return header.IsDelta ? Inflate(ReadDelta) : header.Length;

        long ReadDelta(Inflater inflater)
        {
            Span<byte> start = stackalloc byte[Delta.MaxLengthsLength];
            return Delta.ReadResultLength(start[..inflater.ReadStart(storage, dataOffset, header.Length, start)]);
        }
    }

    /// <summary>The type of an object, without rebuilding it.</summary>
    /// <exception cref="GitInvalidDataException">The pack is corrupted.</exception>
    public GitObjectType ReadType(long offset)
    {
        for (var depth = 0; depth <= PackLimits.MaxDepth; depth++)
        {
            var (header, _) = ReadHeader(storage, offset, algorithm);
            if (!header.IsDelta)
            {
                return (GitObjectType)header.Kind;
            }

            offset = GetBase(offset, header);
        }

        throw CreateTooDeep();
    }

    public void Dispose()
    {
        while (_inflaters.TryTake(out var inflater))
        {
            inflater.Dispose();
        }
    }

    private T Inflate<T>(Func<Inflater, T> read)
    {
        if (!_inflaters.TryTake(out var inflater))
        {
            inflater = new Inflater();
        }

        try
        {
            return read(inflater);
        }
        finally
        {
            _inflaters.Add(inflater);
        }
    }

    private PackObject Read(long offset, Inflater inflater, CancellationToken cancellationToken)
    {
        var deltas = new Stack<(long Offset, long DataOffset, long Length)>();
        while (true)
        {
            if (cache?.Find(storage, offset) is not { } value)
            {
                var (header, dataOffset) = ReadHeader(storage, offset, algorithm);
                if (header.IsDelta)
                {
                    // This also stops cycles, which deltas by ID can form.
                    if (deltas.Count == PackLimits.MaxDepth)
                    {
                        throw CreateTooDeep();
                    }

                    deltas.Push((offset, dataOffset, header.Length));
                    offset = GetBase(offset, header);
                    continue;
                }

                var content = inflater.Read(storage, dataOffset, header.Length, limits.MaxContentLength, cancellationToken);
                value = new PackObject((GitObjectType)header.Kind, content);
            }

            while (deltas.TryPop(out var delta))
            {
                // Only the bases are kept: other objects may never be needed again.
                cache?.Add(storage, offset, value);
                var data = inflater.Read(storage, delta.DataOffset, delta.Length, limits.MaxContentLength, cancellationToken);
                value = new PackObject(value.Type, Delta.Apply(value.Content.Span, data, limits.MaxContentLength));
                offset = delta.Offset;
            }

            return value;
        }
    }

    internal static (PackEntryHeader Header, long DataOffset) ReadHeader(IPackStorage storage, long offset, GitHashAlgorithm algorithm)
    {
        Span<byte> buffer = stackalloc byte[PackEntryHeader.MaxLength];
        var length = PackEntryHeader.Read(buffer[..storage.Read(offset, buffer)], algorithm, out var header);
        return length > 0
            ? (header, offset + length)
            : throw new GitInvalidDataException("The pack ends in the middle of an object.");
    }

    internal static long GetBaseOffset(long offset, long distance) =>
        distance > 0 && distance < offset
            ? offset - distance
            : throw new GitInvalidDataException("The base of a delta is outside of the pack.");

    private static GitInvalidDataException CreateTooDeep() => new("The pack contains a chain of deltas that is too long.");

    private long GetBase(long offset, PackEntryHeader header) => header.Kind == PackEntryKind.OffsetDelta
        ? GetBaseOffset(offset, header.BaseDistance)
        : find(header.BaseId) ?? throw new GitInvalidDataException($"The base {header.BaseId} of a delta is not in the pack.");
}
