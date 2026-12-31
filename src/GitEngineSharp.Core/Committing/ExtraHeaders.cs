using System.Buffers;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Committing;

/// <summary>The headers of a commit that have no meaning of their own here, copied without decoding them.</summary>
internal static class ExtraHeaders
{
    private static readonly byte[][] SignatureStarts =
    [
        [.. "-----BEGIN PGP SIGNATURE-----"u8],
        [.. "-----BEGIN PGP MESSAGE-----"u8],
        [.. "-----BEGIN SIGNED MESSAGE-----"u8],
        [.. "-----BEGIN SSH SIGNATURE-----"u8],
    ];

    /// <summary>Gives the headers that Git keeps when a commit is amended: all of them, except its signature and those that change.</summary>
    /// <param name="commit">The content of the commit.</param>
    public static byte[] Read(ReadOnlySpan<byte> commit)
    {
        var output = new ArrayBufferWriter<byte>();
        var (headers, _) = HeaderFormat.Split(commit);
        while (!headers.IsEmpty)
        {
            var (name, value) = HeaderFormat.ReadHeader(ref headers);
            if (!IsReplaced(name))
            {
                Write(output, name, value);
            }
        }

        return output.WrittenSpan.ToArray();
    }

    /// <summary>Gives the header that keeps the signature of a tag that is merged, or nothing if the tag is not signed.</summary>
    /// <param name="tag">The content of the tag.</param>
    public static byte[] CreateMergeTag(ReadOnlySpan<byte> tag)
    {
        var (_, message) = HeaderFormat.Split(tag);
        var output = new ArrayBufferWriter<byte>();
        if (IsSigned(message))
        {
            Write(output, "mergetag"u8, tag[^1] == '\n' ? tag[..^1] : tag);
        }

        return output.WrittenSpan.ToArray();
    }

    /// <summary>Adds headers after those of a commit.</summary>
    public static byte[] Insert(ReadOnlySpan<byte> commit, ReadOnlySpan<byte> headers)
    {
        var end = commit.IndexOf("\n\n"u8) + 1;
        return [.. commit[..end], .. headers, .. commit[end..]];
    }

    private static bool IsSigned(ReadOnlySpan<byte> message)
    {
        while (!message.IsEmpty)
        {
            foreach (var start in SignatureStarts)
            {
                if (message.StartsWith(start))
                {
                    return true;
                }
            }

            message = message[(message.IndexOf((byte)'\n') is >= 0 and var end ? end + 1 : message.Length)..];
        }

        return false;
    }

    private static bool IsReplaced(ReadOnlySpan<byte> name) =>
        name.SequenceEqual("tree"u8) || name.SequenceEqual("parent"u8) || name.SequenceEqual("author"u8) || name.SequenceEqual("committer"u8)
        || name.SequenceEqual("encoding"u8) || name.SequenceEqual("gpgsig"u8) || name.SequenceEqual("gpgsig-sha256"u8);

    private static void Write(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
    {
        output.Write(name);
        do
        {
            var end = value.IndexOf((byte)'\n');
            output.Write(" "u8);
            output.Write(end < 0 ? value : value[..end]);
            output.Write("\n"u8);
            value = end < 0 ? default : value[(end + 1)..];
        }
        while (!value.IsEmpty);
    }
}
