using System.Buffers;
using System.Text;

namespace GitEngineSharp.Conversion;

/// <summary>The attribute "ident": "$Id$" in the repository, "$Id: hash $" in the working tree.</summary>
internal static class IdentKeyword
{
    private const int StartLength = 3;

    private static ReadOnlySpan<byte> Start => "$Id"u8;

    /// <summary>Removes the IDs.</summary>
    public static ReadOnlyMemory<byte> ToRepository(ReadOnlyMemory<byte> content) =>
        Replace(content, "$Id$"u8, inside => !inside.IsEmpty);

    /// <summary>Writes the ID of the content. Another one that seems to come from another tool than Git is kept.</summary>
    /// <param name="content">The content of the repository.</param>
    /// <param name="id">Its ID.</param>
    public static ReadOnlyMemory<byte> ToWorkingTree(ReadOnlyMemory<byte> content, ObjectId id) =>
        Replace(content, Encoding.ASCII.GetBytes($"$Id: {id} $"), inside => !IsForeign(inside));

    /// <summary>Whether there is a space elsewhere than after the colon or at the end.</summary>
    private static bool IsForeign(ReadOnlySpan<byte> inside) => inside.Length > 3 && inside[2..^1].Contains((byte)' ');

    /// <summary>Replaces "$Id$" and "$Id:...$" on a single line.</summary>
    /// <param name="content">The content.</param>
    /// <param name="replacement">What to write instead.</param>
    /// <param name="isReplaced">Receives what is between "$Id" and the last dollar, colon included.</param>
    private static ReadOnlyMemory<byte> Replace(ReadOnlyMemory<byte> content, ReadOnlySpan<byte> replacement, Func<ReadOnlySpan<byte>, bool> isReplaced)
    {
        ArrayBufferWriter<byte>? result = null;
        var text = content.Span;
        var copied = 0;
        var position = 0;
        while (text[position..].IndexOf(Start) is >= 0 and var offset)
        {
            var start = position + offset;
            position = start + StartLength;
            var rest = text[position..];
            var length = rest.IndexOfAny((byte)'$', (byte)'\n');
            if (length < 0 || rest[length] != '$' || (length > 0 && rest[0] != ':') || !isReplaced(rest[..length]))
            {
                continue;
            }

            result ??= new ArrayBufferWriter<byte>(content.Length);
            Write(result, text[copied..start]);
            Write(result, replacement);
            copied = position += length + 1;
        }

        if (result is null)
        {
            return content;
        }

        Write(result, text[copied..]);
        return result.WrittenMemory;
    }

    private static void Write(ArrayBufferWriter<byte> result, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > Array.MaxLength - result.WrittenCount)
        {
            throw new GitException("The content is too large to write the attribute 'ident' in it.");
        }

        result.Write(bytes);
    }
}
