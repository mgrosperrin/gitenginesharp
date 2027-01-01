using System.Buffers;
using System.Security.Cryptography;

namespace GitEngineSharp.Replaying;

/// <summary>Hashes the hunks that are written to it, without their headers, their whitespace and the marks of a missing line feed.</summary>
internal sealed class PatchHash : IBufferWriter<byte>, IDisposable
{
    private static readonly SearchValues<byte> Whitespace = SearchValues.Create(" \t\r\n"u8);

    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private byte[] _buffer = new byte[4096];
    private bool _isLineStart = true;
    private bool _isIgnored;

    /// <summary>Hashes something else than a hunk, as it is.</summary>
    public void Append(ReadOnlySpan<byte> value) => _hash.AppendData(value);

    public string Finish() => Convert.ToHexString(_hash.GetHashAndReset());

    public void Advance(int count)
    {
        var remaining = _buffer.AsSpan(0, count);
        while (!remaining.IsEmpty)
        {
            if (_isLineStart)
            {
                _isIgnored = remaining[0] is (byte)'@' or (byte)'\\';
            }

            var end = remaining.IndexOf((byte)'\n') + 1;
            _isLineStart = end > 0;
            var part = _isLineStart ? remaining[..end] : remaining;
            remaining = remaining[part.Length..];
            while (!_isIgnored && !part.IsEmpty)
            {
                var length = part.IndexOfAny(Whitespace);
                _hash.AppendData(length < 0 ? part : part[..length]);
                part = length < 0 ? [] : part[(length + 1)..];
            }
        }
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        if (sizeHint > _buffer.Length)
        {
            _buffer = new byte[sizeHint];
        }

        return _buffer;
    }

    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    public void Dispose() => _hash.Dispose();
}
