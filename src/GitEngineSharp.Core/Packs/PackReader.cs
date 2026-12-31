namespace GitEngineSharp.Packs;

/// <summary>Reads objects anywhere in a stored pack. An instance is used by one thread at a time.</summary>
/// <param name="storage">The pack.</param>
/// <param name="algorithm">The hash algorithm of the repository.</param>
/// <param name="find">
/// Gives the position of an object from its ID, or null if it is not in the pack. If a hostile pack has several copies of an object,
/// some choices can form a cycle, which gives an error.
/// </param>
/// <param name="limits">What an object may cost.</param>
internal sealed class PackReader(IPackStorage storage, GitHashAlgorithm algorithm, Func<ObjectId, long?> find, PackLimits limits) : IDisposable
{
    private readonly Inflater _inflater = new();

    /// <summary>Rebuilds an object, following its deltas without recursion.</summary>
    /// <exception cref="GitInvalidDataException">The pack is corrupted, or the object exceeds a limit.</exception>
    public PackObject Read(long offset, CancellationToken cancellationToken)
    {
        var deltas = new Stack<(long DataOffset, long Length)>();
        while (true)
        {
            var (header, dataOffset) = ReadHeader(storage, offset, algorithm);
            if (!header.IsDelta)
            {
                var content = _inflater.Read(storage, dataOffset, header.Length, limits.MaxContentLength, cancellationToken);
                while (deltas.TryPop(out var delta))
                {
                    content = Delta.Apply(
                        content,
                        _inflater.Read(storage, delta.DataOffset, delta.Length, limits.MaxContentLength, cancellationToken),
                        limits.MaxContentLength);
                }

                return new PackObject((GitObjectType)header.Kind, content);
            }

            // This also stops cycles, which deltas by ID can form.
            if (deltas.Count == PackLimits.MaxDepth)
            {
                throw new GitInvalidDataException("The pack contains a chain of deltas that is too long.");
            }

            deltas.Push((dataOffset, header.Length));
            offset = header.Kind == PackEntryKind.OffsetDelta
                ? GetBaseOffset(offset, header.BaseDistance)
                : find(header.BaseId) ?? throw new GitInvalidDataException($"The base {header.BaseId} of a delta is not in the pack.");
        }
    }

    public void Dispose() => _inflater.Dispose();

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
}
