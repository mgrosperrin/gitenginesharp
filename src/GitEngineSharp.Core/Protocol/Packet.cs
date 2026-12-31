namespace GitEngineSharp.Protocol;

internal enum PacketType
{
    /// <summary>The connection ended properly, between two packets.</summary>
    End,
    Data,
    Flush,
    Delimiter,
    ResponseEnd,
}

/// <summary>A "pkt-line" packet.</summary>
/// <param name="Type">What the packet is.</param>
/// <param name="Data">The content of a data packet, valid until the next read.</param>
internal readonly record struct Packet(PacketType Type, ReadOnlyMemory<byte> Data = default)
{
    /// <summary>The content without its final line feed, which is optional in the protocol.</summary>
    public ReadOnlySpan<byte> Line => Data.Span is [.. var line, (byte)'\n'] ? line : Data.Span;
}
