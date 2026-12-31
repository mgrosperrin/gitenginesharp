using System.Buffers;
using System.IO.Compression;

namespace GitEngineSharp.Repositories;

/// <summary>
/// Decompresses the file of an object. Unlike <see cref="ZLibStream"/>, it detects a file that is incomplete, even by a single byte, or
/// that has something after the object.
/// </summary>
internal sealed class LooseObjectReader(FileStream file, ObjectId id) : IDisposable
{
    private readonly ZLibDecoder _decoder = new();
    private readonly byte[] _input = ArrayPool<byte>.Shared.Rent(16 * 1024);
    private int _position;
    private int _end;
    private bool _isDone;

    /// <summary>Reads the next bytes.</summary>
    /// <returns>Their number, or zero once the end is reached and correct.</returns>
    /// <exception cref="GitInvalidDataException">The file is corrupted.</exception>
    public int Read(Span<byte> output)
    {
        while (!_isDone)
        {
            var status = _decoder.Decompress(_input.AsSpan(_position, _end - _position), output, out var consumed, out var written);
            _position += consumed;
            if (status == OperationStatus.Done)
            {
                _isDone = _position == _end && !ReadFile() ? true : throw CreateCorrupted();
            }
            else if (status == OperationStatus.InvalidData
                || (status == OperationStatus.NeedMoreData && written == 0 && (_position != _end || !ReadFile())))
            {
                throw CreateCorrupted();
            }

            if (written > 0)
            {
                return written;
            }
        }

        return 0;
    }

    public GitInvalidDataException CreateCorrupted() => new($"The file of the object {id} is corrupted.");

    public void Dispose()
    {
        _decoder.Dispose();
        ArrayPool<byte>.Shared.Return(_input);
    }

    private bool ReadFile()
    {
        _position = 0;
        _end = file.Read(_input);
        return _end > 0;
    }
}
