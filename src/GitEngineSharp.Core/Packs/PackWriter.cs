using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Security.Cryptography;
using GitEngineSharp.Hashing;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Packs;

/// <summary>Writes a version 2 pack without deltas, as a stream: neither the pack nor a large object is held in memory.</summary>
internal sealed class PackWriter : IDisposable
{
    private const int BufferSize = 16 * 1024;
    private const int FlushThreshold = 64 * 1024;
    private const int MaxEntryHeaderLength = 10;

    private readonly PipeWriter _output;
    private readonly GitHashAlgorithm _algorithm;
    private readonly IncrementalHash _checksum;
    private readonly IncrementalHash _contentHash;
    private readonly ZLibEncoder _encoder = new();
    private int _unflushed;

    private PackWriter(PipeWriter output, GitHashAlgorithm algorithm)
    {
        _output = output;
        _algorithm = algorithm;
        _checksum = FastHash.Create(algorithm);
        _contentHash = FastHash.Create(algorithm);
    }

    /// <summary>Writes a pack and flushes it, without completing the output.</summary>
    /// <param name="output">Where to write.</param>
    /// <param name="objects">The objects, without duplicates.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The checksum of the pack.</returns>
    /// <exception cref="IOException">The reader stopped, or a content is no longer the one that was added.</exception>
    public static async ValueTask<ObjectId> WriteAsync(
        PipeWriter output, IReadOnlyCollection<ObjectSource> objects, GitHashAlgorithm algorithm, CancellationToken cancellationToken)
    {
        using var writer = new PackWriter(output, algorithm);
        writer.WriteHeader(objects.Count);
        foreach (var source in objects)
        {
            await writer.WriteObjectAsync(source, cancellationToken).ConfigureAwait(false);
        }

        var checksum = FastHash.Finish(writer._checksum);
        checksum.CopyTo(output.GetSpan(checksum.ByteLength));
        output.Advance(checksum.ByteLength);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return checksum;
    }

    public void Dispose()
    {
        _checksum.Dispose();
        _contentHash.Dispose();
        _encoder.Dispose();
    }

    private void WriteHeader(int count)
    {
        var header = _output.GetSpan(12);
        "PACK"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], 2);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)count);
        Advance(header, 12);
    }

    private async ValueTask WriteObjectAsync(ObjectSource source, CancellationToken cancellationToken)
    {
        if (source.Id.Algorithm != _algorithm)
        {
            throw new ArgumentException("An object uses another hash algorithm than the pack.", nameof(source));
        }

        WriteEntryHeader(source.Type, source.Length);
        _encoder.Reset();
        _contentHash.AppendData(GetObjectHeader(source, stackalloc byte[ObjectHeader.MaxLength]));
        if (source.Memory is { } memory)
        {
            await CompressAsync(memory, isFinal: true, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WriteStreamAsync(source, cancellationToken).ConfigureAwait(false);
        }

        // The content was read a first time to compute its ID. It could have changed since.
        if (FastHash.Finish(_contentHash) != source.Id)
        {
            throw CreateChangedException(source);
        }
    }

    private async ValueTask WriteStreamAsync(ObjectSource source, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var stream = await source.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var remaining = source.Length;
                int read;
                while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    remaining -= read;
                    if (remaining < 0)
                    {
                        throw CreateChangedException(source);
                    }

                    await CompressAsync(buffer.AsMemory(0, read), isFinal: false, cancellationToken).ConfigureAwait(false);
                }

                if (remaining != 0)
                {
                    throw CreateChangedException(source);
                }
            }

            await CompressAsync(default, isFinal: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async ValueTask CompressAsync(ReadOnlyMemory<byte> data, bool isFinal, CancellationToken cancellationToken)
    {
        while (!CompressNext(ref data, isFinal))
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Compresses until everything is consumed, or until it is time to flush the output.</summary>
    /// <returns>Whether everything is consumed.</returns>
    private bool CompressNext(ref ReadOnlyMemory<byte> data, bool isFinal)
    {
        while (_unflushed < FlushThreshold)
        {
            // Compresses by blocks, so that a large content is not hashed long before it is sent.
            var block = data.Span[..Math.Min(data.Length, BufferSize)];
            var isLast = isFinal && block.Length == data.Length;
            var destination = _output.GetSpan(BufferSize);
            var status = _encoder.Compress(block, destination, out var consumed, out var written, isLast);
            if (status == OperationStatus.InvalidData)
            {
                throw new InvalidOperationException("The compression failed.");
            }

            _contentHash.AppendData(block[..consumed]);
            Advance(destination, written);
            data = data[consumed..];
            if (data.IsEmpty && status == OperationStatus.Done)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes the type and the size: 4 bits of size in the first byte, then 7 bits per byte, lowest first.</summary>
    private void WriteEntryHeader(GitObjectType type, long size)
    {
        var header = _output.GetSpan(MaxEntryHeaderLength);
        var length = 0;
        var current = ((int)type << 4) | (int)(size & 0x0F);
        size >>= 4;
        while (size != 0)
        {
            header[length++] = (byte)(current | 0x80);
            current = (int)(size & 0x7F);
            size >>= 7;
        }

        header[length++] = (byte)current;
        Advance(header, length);
    }

    private static ReadOnlySpan<byte> GetObjectHeader(ObjectSource source, Span<byte> buffer) =>
        buffer[..ObjectHeader.Write(buffer, source.Type, source.Length)];

    private void Advance(ReadOnlySpan<byte> buffer, int length)
    {
        _checksum.AppendData(buffer[..length]);
        _output.Advance(length);
        _unflushed += length;
    }

    private async ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        _unflushed = 0;
        var result = await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (result.IsCanceled)
        {
            throw new OperationCanceledException("Writing the pack was canceled.");
        }

        if (result.IsCompleted)
        {
            throw new IOException("The reader stopped before the end of the pack.");
        }
    }

    private static IOException CreateChangedException(ObjectSource source) =>
        new($"The content of object {source.Id} changed after it was added.");
}
