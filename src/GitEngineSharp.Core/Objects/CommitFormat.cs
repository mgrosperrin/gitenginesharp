using System.Buffers;
using System.Text;

namespace GitEngineSharp.Objects;

internal sealed record CommitFields(
    ObjectId TreeId,
    ObjectId[] ParentIds,
    GitIdentity Author,
    GitIdentity Committer,
    string Message,
    GitObjectHeader[] AdditionalHeaders);

/// <summary>The serialized form of a commit: headers, an empty line, then the message.</summary>
internal static class CommitFormat
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static byte[] Write(CommitFields fields)
    {
        var writer = new ArrayBufferWriter<byte>(512);
        WriteId(writer, "tree "u8, fields.TreeId);
        foreach (var parent in fields.ParentIds)
        {
            WriteId(writer, "parent "u8, parent);
        }

        writer.Write("author "u8);
        IdentityFormat.Write(writer, fields.Author);
        writer.Write("\ncommitter "u8);
        IdentityFormat.Write(writer, fields.Committer);
        writer.Write("\n\n"u8);
        StrictUtf8.GetBytes(fields.Message, writer);
        return writer.WrittenSpan.ToArray();
    }

    public static CommitFields Read(ReadOnlySpan<byte> content, GitHashAlgorithm algorithm)
    {
        var (headers, message) = Split(content);
        var tree = ReadId(ref headers, "tree "u8, algorithm)
            ?? throw new GitInvalidDataException("The commit has no valid tree.");
        var parents = new List<ObjectId>();
        while (headers.StartsWith("parent "u8))
        {
            parents.Add(ReadId(ref headers, "parent "u8, algorithm)
                ?? throw new GitInvalidDataException("The commit has an invalid parent."));
        }

        // The encoding applies to the whole commit, including the headers that come before it.
        var encoding = FindEncoding(headers);
        GitIdentity? author = null;
        GitIdentity? committer = null;
        var additional = new List<GitObjectHeader>();
        while (!headers.IsEmpty)
        {
            var (name, value) = ReadHeader(ref headers);
            if (author is null && name.SequenceEqual("author"u8))
            {
                author = IdentityFormat.Read(value, encoding);
            }
            else if (committer is null && name.SequenceEqual("committer"u8))
            {
                committer = IdentityFormat.Read(value, encoding);
            }
            else
            {
                additional.Add(new GitObjectHeader(encoding.GetString(name), encoding.GetString(value)));
            }
        }

        return new CommitFields(
            tree, [.. parents], author ?? GitIdentity.Empty, committer ?? GitIdentity.Empty, encoding.GetString(message), [.. additional]);
    }

    private static void WriteId(ArrayBufferWriter<byte> writer, ReadOnlySpan<byte> name, ObjectId id)
    {
        writer.Write(name);
        var length = id.ByteLength * 2;
        id.CopyHexTo(writer.GetSpan(length)[..length]);
        writer.Advance(length);
        writer.Write("\n"u8);
    }

    /// <summary>Separates the headers, each with its line feed, from the message.</summary>
    private static SplitResult Split(ReadOnlySpan<byte> content)
    {
        var end = content.IndexOf("\n\n"u8);
        return end < 0 ? new SplitResult(content, default) : new SplitResult(content[..(end + 1)], content[(end + 2)..]);
    }

    private static ObjectId? ReadId(ref ReadOnlySpan<byte> headers, ReadOnlySpan<byte> name, GitHashAlgorithm algorithm)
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

    private static Encoding FindEncoding(ReadOnlySpan<byte> headers)
    {
        while (!headers.IsEmpty)
        {
            var (name, value) = ReadHeader(ref headers);
            if (name.SequenceEqual("encoding"u8))
            {
                return GetEncoding(Encoding.ASCII.GetString(value));
            }
        }

        return Encoding.UTF8;
    }

    private static Encoding GetEncoding(string name)
    {
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (ArgumentException)
        {
            // Unknown name: Git also shows the bytes as they are.
            return Encoding.UTF8;
        }
    }

    /// <summary>Reads a header. The next lines that start with a space belong to its value.</summary>
    private static HeaderResult ReadHeader(ref ReadOnlySpan<byte> headers)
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

    private readonly ref struct SplitResult(ReadOnlySpan<byte> headers, ReadOnlySpan<byte> message)
    {
        private readonly ReadOnlySpan<byte> _headers = headers;
        private readonly ReadOnlySpan<byte> _message = message;

        public void Deconstruct(out ReadOnlySpan<byte> headers, out ReadOnlySpan<byte> message)
        {
            headers = _headers;
            message = _message;
        }
    }

    private readonly ref struct HeaderResult(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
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
