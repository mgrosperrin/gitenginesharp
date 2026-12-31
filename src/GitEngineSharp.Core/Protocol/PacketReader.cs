using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;

namespace GitEngineSharp.Protocol;

/// <summary>Reads packets: a length in four hexadecimal digits that includes itself, then the content.</summary>
internal sealed class PacketReader(PipeReader input)
{
    /// <summary>The longest packet that the protocol allows, with its length.</summary>
    public const int MaxPacketLength = 65520;

    public const int LengthSize = 4;

    private readonly byte[] _buffer = new byte[MaxPacketLength - LengthSize];

    /// <exception cref="GitInvalidDataException">The packet is malformed or truncated.</exception>
    /// <exception cref="GitServerException">The server sent an error packet.</exception>
    public async ValueTask<Packet> ReadAsync(CancellationToken cancellationToken)
    {
        var header = _buffer.AsMemory(0, LengthSize);
        if (!await TryFillAsync(header, cancellationToken).ConfigureAwait(false))
        {
            return new Packet(PacketType.End);
        }

        if (!ushort.TryParse(header.Span, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length))
        {
            throw new GitInvalidDataException("The server sent a packet without a valid length.");
        }

        switch (length)
        {
            case 0:
                return new Packet(PacketType.Flush);
            case 1:
                return new Packet(PacketType.Delimiter);
            case 2:
                return new Packet(PacketType.ResponseEnd);
            case 3 or > MaxPacketLength:
                throw new GitInvalidDataException("The server sent a packet with a forbidden length.");
        }

        var data = _buffer.AsMemory(0, length - LengthSize);
        if (!data.IsEmpty && !await TryFillAsync(data, cancellationToken).ConfigureAwait(false))
        {
            throw CreateTruncatedException();
        }

        var packet = new Packet(PacketType.Data, data);
        return packet.Line.StartsWith("ERR "u8)
            ? throw new GitServerException($"The server reported an error: {Encoding.UTF8.GetString(packet.Line[4..])}")
            : packet;
    }

    /// <summary>Fills the whole destination.</summary>
    /// <returns>False if the input ended before the first byte.</returns>
    private async ValueTask<bool> TryFillAsync(Memory<byte> destination, CancellationToken cancellationToken)
    {
        var result = await input.ReadAtLeastAsync(destination.Length, cancellationToken).ConfigureAwait(false);
        var buffer = result.Buffer;
        if (result.IsCanceled)
        {
            input.AdvanceTo(buffer.Start);
            throw new OperationCanceledException("Reading from the server was canceled.");
        }

        if (buffer.Length < destination.Length)
        {
            var isEmpty = buffer.IsEmpty;
            input.AdvanceTo(buffer.End);
            return isEmpty ? false : throw CreateTruncatedException();
        }

        var data = buffer.Slice(0, destination.Length);
        data.CopyTo(destination.Span);
        input.AdvanceTo(data.End);
        return true;
    }

    private static GitInvalidDataException CreateTruncatedException() => new("The connection ended in the middle of a packet.");
}
