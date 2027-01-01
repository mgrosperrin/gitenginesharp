using System.Buffers;
using System.Text;

namespace GitEngineSharp.Objects;

/// <summary>What commits and tags have in common: headers, an empty line, then a message.</summary>
internal static class HeaderFormat
{
    public static void WriteId(ArrayBufferWriter<byte> writer, ReadOnlySpan<byte> name, ObjectId id)
    {
        writer.Write(name);
        var length = id.ByteLength * 2;
        id.CopyHexTo(writer.GetSpan(length)[..length]);
        writer.Advance(length);
        writer.Write("\n"u8);
    }

    /// <summary>Separates the headers, each with its line feed, from the message.</summary>
    public static SplitResult Split(ReadOnlySpan<byte> content)
    {
        var end = content.IndexOf("\n\n"u8);
        return end < 0 ? new SplitResult(content, default) : new SplitResult(content[..(end + 1)], content[(end + 2)..]);
    }

    public static ObjectId? ReadId(ref ReadOnlySpan<byte> headers, ReadOnlySpan<byte> name, GitHashAlgorithm algorithm)
    {
        var length = name.Length + (ObjectId.GetByteLength(algorithm) * 2);
        if (headers.Length <= length
            || !headers.StartsWith(name)
            || headers[length] != '\n'
            || !ObjectId.TryParse(headers[name.Length..length], out var id))
        {
            return null;
        }

        headers = headers[(length + 1)..];
        return id;
    }

    public static Encoding? FindEncoding(ReadOnlySpan<byte> headers) => FindEncodingName(headers) is { } name ? GitText.GetEncoding(name) : null;

    /// <summary>Finds the encoding that an object declares, or returns null if there is none: this is then UTF-8.</summary>
    public static string? FindEncodingName(ReadOnlySpan<byte> headers)
    {
        while (!headers.IsEmpty)
        {
            var (name, value) = ReadHeader(ref headers);
            if (name.SequenceEqual("encoding"u8))
            {
                return Encoding.ASCII.GetString(value);
            }
        }

        return null;
    }

    /// <summary>Reads a header. The next lines that start with a space belong to its value.</summary>
    public static HeaderResult ReadHeader(ref ReadOnlySpan<byte> headers)
    {
        var end = 0;
        var continued = false;
        while (true)
        {
            var length = headers[end..].IndexOf((byte)'\n');
            if (length < 0)
            {
                end = headers.Length;
                break;
            }

            end += length;
            if (end + 1 >= headers.Length || headers[end + 1] != ' ')
            {
                break;
            }

            continued = true;
            end++;
        }

        var line = headers[..end];
        headers = headers[Math.Min(end + 1, headers.Length)..];
        var separator = line.IndexOf((byte)' ');
        if (separator < 0)
        {
            return new HeaderResult(line, default);
        }

        var value = line[(separator + 1)..];
        return new HeaderResult(line[..separator], continued ? RemoveContinuations(value) : value);
    }

    private static byte[] RemoveContinuations(ReadOnlySpan<byte> value)
    {
        var result = new byte[value.Length];
        var length = 0;
        for (var i = 0; i < value.Length; i++)
        {
            result[length++] = value[i];
            if (value[i] == '\n')
            {
                i++;
            }
        }

        return result[..length];
    }

    internal readonly ref struct SplitResult(ReadOnlySpan<byte> headers, ReadOnlySpan<byte> message)
    {
        private readonly ReadOnlySpan<byte> _headers = headers;
        private readonly ReadOnlySpan<byte> _message = message;

        public ReadOnlySpan<byte> Headers => _headers;

        public void Deconstruct(out ReadOnlySpan<byte> headers, out ReadOnlySpan<byte> message)
        {
            headers = _headers;
            message = _message;
        }
    }

    internal readonly ref struct HeaderResult(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
    {
        private readonly ReadOnlySpan<byte> _name = name;
        private readonly ReadOnlySpan<byte> _value = value;

        public void Deconstruct(out ReadOnlySpan<byte> name, out ReadOnlySpan<byte> value)
        {
            name = _name;
            value = _value;
        }
    }
}
