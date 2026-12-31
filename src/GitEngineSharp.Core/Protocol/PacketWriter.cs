using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace GitEngineSharp.Protocol;

internal static class PacketWriter
{
    public static void WritePacket(IBufferWriter<byte> output, ReadOnlySpan<byte> data)
    {
        var length = data.Length + PacketReader.LengthSize;
        if (length > PacketReader.MaxPacketLength)
        {
            throw new ArgumentException("The data does not fit in a packet.", nameof(data));
        }

        var span = output.GetSpan(length);
        Utf8Formatter.TryFormat(length, span, out _, new StandardFormat('x', PacketReader.LengthSize));
        data.CopyTo(span[PacketReader.LengthSize..]);
        output.Advance(length);
    }

    public static void WriteLine(IBufferWriter<byte> output, string text) => WritePacket(output, Encoding.UTF8.GetBytes(text + "\n"));

    public static void WriteDelimiter(IBufferWriter<byte> output) => output.Write("0001"u8);

    public static void WriteFlush(IBufferWriter<byte> output) => output.Write("0000"u8);
}
