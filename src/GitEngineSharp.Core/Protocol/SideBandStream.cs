using System.Text;

namespace GitEngineSharp.Protocol;

/// <summary>
/// Reads the data of a "side-band-64k" response, whose packets carry data (1), messages for humans (2) or a fatal
/// error (3). The end of the stream is the flush packet that ends the response.
/// </summary>
internal sealed class SideBandStream(PacketReader input, ServerMessages messages) : Stream
{
    private ReadOnlyMemory<byte> _current;
    private bool _isFinished;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (_current.IsEmpty && !_isFinished && !buffer.IsEmpty)
        {
            var packet = await input.ReadAsync(cancellationToken).ConfigureAwait(false);
            switch (packet.Type)
            {
                case PacketType.Flush:
                    _isFinished = true;
                    break;
                case PacketType.Data when packet.Data.Length > 0:
                    ReadBand(packet.Data.Span[0], packet.Data[1..]);
                    break;
                case PacketType.End:
                    throw new GitInvalidDataException("The connection ended before the end of the response.");
                default:
                    throw new GitInvalidDataException("The server sent an unexpected packet.");
            }
        }

        var length = Math.Min(buffer.Length, _current.Length);
        _current[..length].CopyTo(buffer);
        _current = _current[length..];
        return length;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private void ReadBand(byte band, ReadOnlyMemory<byte> data)
    {
        switch (band)
        {
            case 1:
                _current = data;
                break;
            case 2:
                messages.Append(data.Span);
                break;
            case 3:
                throw new GitServerException($"The server reported an error: {Encoding.UTF8.GetString(data.Span).Trim()}");
            default:
                throw new GitInvalidDataException("The server used an unknown side band.");
        }
    }
}
