using System.Buffers;
using System.IO.Compression;

namespace GitEngineSharp.Packs;

/// <summary>
/// Decompresses the data of one object after another. The announced size is checked, but never used to reserve memory.
/// </summary>
internal sealed class Inflater : IDisposable
{
    private const int InitialLength = 64 * 1024;

    private readonly ZLibDecoder _decoder = new();
    private readonly byte[] _input = new byte[InitialLength];
    private readonly byte[] _output = new byte[InitialLength];
    private long _expected;
    private long _written;

    /// <summary>Starts another object.</summary>
    public void Start(long length)
    {
        _decoder.Reset();
        _expected = length;
        _written = 0;
    }

    /// <summary>Decompresses a part of the current object.</summary>
    /// <param name="source">The compressed data that are available. They can go on beyond the object.</param>
    /// <param name="consumed">How much of it was used.</param>
    /// <param name="data">What it gives, valid until the next call.</param>
    /// <returns>Whether the object is complete.</returns>
    /// <exception cref="GitInvalidDataException">The data are malformed or do not have the announced size.</exception>
    public bool Continue(ReadOnlySpan<byte> source, out int consumed, out ReadOnlySpan<byte> data)
    {
        var status = _decoder.Decompress(source, _output, out consumed, out var written);
        _written += written;
        data = _output.AsSpan(0, written);
        if (status == OperationStatus.InvalidData
            || _written > _expected
            || (status == OperationStatus.Done && _written != _expected)
            || (status == OperationStatus.NeedMoreData && consumed < source.Length))
        {
            throw new GitInvalidDataException("The pack contains an object whose data are corrupted.");
        }

        return status == OperationStatus.Done;
    }

    /// <summary>Decompresses a whole object that is already stored.</summary>
    public byte[] Read(IPackStorage storage, long offset, long length, long maxLength, CancellationToken cancellationToken)
    {
        if (length > maxLength)
        {
            throw new GitInvalidDataException($"The pack contains an object of {length} bytes, more than the limit of {maxLength}.");
        }

        Start(length);
        var result = length == 0 ? [] : GC.AllocateUninitializedArray<byte>((int)Math.Min(length, InitialLength));
        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Compression rarely makes data larger, and the rest belongs to other objects.
            var read = storage.Read(offset, _input.AsSpan(0, (int)Math.Min(_input.Length, length - total + 64)));
            if (read == 0)
            {
                throw new GitInvalidDataException("The pack ends in the middle of an object.");
            }

            offset += read;
            var source = _input.AsSpan(0, read);
            while (!source.IsEmpty)
            {
                var isDone = Continue(source, out var consumed, out var data);
                source = source[consumed..];
                if (total + data.Length > result.Length)
                {
                    // The size is only believed as far as the data confirm it.
                    Array.Resize(ref result, (int)Math.Min(length, Math.Max(total + data.Length, result.Length * 2L)));
                }

                data.CopyTo(result.AsSpan(total));
                total += data.Length;
                if (isDone)
                {
                    return result;
                }
            }
        }
    }

    /// <summary>Decompresses only the start of an object that is already stored.</summary>
    /// <returns>How many bytes were read: fewer than asked if the object is smaller.</returns>
    /// <exception cref="GitInvalidDataException">The data are malformed.</exception>
    public int ReadStart(IPackStorage storage, long offset, long length, Span<byte> destination)
    {
        Start(length);
        var total = 0;
        while (true)
        {
            var read = storage.Read(offset, _input.AsSpan(0, 256));
            if (read == 0)
            {
                throw new GitInvalidDataException("The pack ends in the middle of an object.");
            }

            offset += read;
            var source = _input.AsSpan(0, read);
            while (!source.IsEmpty)
            {
                var isDone = Continue(source, out var consumed, out var data);
                source = source[consumed..];
                data = data[..Math.Min(data.Length, destination.Length - total)];
                data.CopyTo(destination[total..]);
                total += data.Length;
                if (isDone || total == destination.Length)
                {
                    return total;
                }
            }
        }
    }

    public void Dispose() => _decoder.Dispose();
}
