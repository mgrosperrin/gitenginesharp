using System.Buffers;
using System.IO.Pipelines;
using System.Security.Cryptography;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Packs;

/// <summary>Reads the bytes of a pack once, while storing them and computing their checksums.</summary>
internal sealed class PackInput(PipeReader reader, IPackStorage storage, GitHashAlgorithm algorithm, long maxLength) : IDisposable
{
    private readonly IncrementalHash _checksum = FastHash.Create(algorithm);
    private readonly byte[] _header = new byte[PackEntryHeader.MaxLength];
    private ReadOnlyMemory<byte> _segment;
    private ReadOnlySequence<byte>? _buffer;
    private int _position;
    private int _stored;
    private uint _crc;

    /// <summary>The position in the pack.</summary>
    public long Position => storage.Length + _position - _stored;

    /// <summary>The bytes that are available. Empty until <see cref="FillAsync"/>.</summary>
    public ReadOnlySpan<byte> Available => _segment.Span[_position..];

    /// <summary>Uses some of the available bytes.</summary>
    public void Advance(int count) => _position += count;

    /// <summary>Waits until bytes are available.</summary>
    /// <exception cref="GitInvalidDataException">There are none left.</exception>
    public async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        while (_position == _segment.Length)
        {
            Release();
            if (storage.Length >= maxLength)
            {
                throw new GitInvalidDataException($"The pack exceeds the limit of {maxLength} bytes.");
            }

            var result = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            _buffer = result.Buffer;
            _segment = result.Buffer.First;
            if (result.IsCanceled)
            {
                throw new OperationCanceledException("Reading the pack was canceled.");
            }

            if (result.IsCompleted && result.Buffer.IsEmpty)
            {
                throw new GitInvalidDataException("The pack ends too early.");
            }
        }
    }

    /// <summary>Starts an object, and returns the CRC of the previous one.</summary>
    public uint RestartCrc()
    {
        Store();
        var crc = _crc;
        _crc = 0;
        return crc;
    }

    public async ValueTask<PackEntryHeader> ReadHeaderAsync(CancellationToken cancellationToken)
    {
        await FillAsync(cancellationToken).ConfigureAwait(false);
        var length = PackEntryHeader.Read(Available, algorithm, out var header);
        if (length > 0)
        {
            Advance(length);
            return header;
        }

        // The header is split: it is put together.
        for (var available = 0; length == 0;)
        {
            await FillAsync(cancellationToken).ConfigureAwait(false);
            _header[available++] = Available[0];
            Advance(1);
            length = PackEntryHeader.Read(_header.AsSpan(0, available), algorithm, out header);
        }

        return header;
    }

    public async ValueTask ReadAsync(Memory<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            await FillAsync(cancellationToken).ConfigureAwait(false);
            var length = Math.Min(Available.Length, destination.Length);
            Available[..length].CopyTo(destination.Span);
            Advance(length);
            destination = destination[length..];
        }
    }

    /// <summary>Reads the checksum that ends the pack, and compares it. It is stored too.</summary>
    /// <exception cref="GitInvalidDataException">The pack was altered.</exception>
    public async ValueTask<ObjectId> ReadChecksumAsync(CancellationToken cancellationToken)
    {
        Store();
        var expected = FastHash.Finish(_checksum);
        var bytes = new byte[expected.ByteLength];
        await ReadAsync(bytes, cancellationToken).ConfigureAwait(false);
        Release();
        return new ObjectId(bytes) == expected
            ? expected
            : throw new GitInvalidDataException("The checksum of the pack is wrong: it was altered or truncated.");
    }

    public void Dispose()
    {
        Release();
        _checksum.Dispose();
    }

    private void Store()
    {
        var data = _segment.Span[_stored.._position];
        _checksum.AppendData(data);
        _crc = Crc32.Append(_crc, data);
        storage.Append(data);
        _stored = _position;
    }

    private void Release()
    {
        Store();
        if (_buffer is { } buffer)
        {
            // What follows the pack, if anything, is left to the caller.
            reader.AdvanceTo(buffer.GetPosition(_position));
            _buffer = null;
        }

        (_segment, _position, _stored) = (default, 0, 0);
    }
}
