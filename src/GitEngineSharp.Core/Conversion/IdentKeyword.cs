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

    /// <summary>
    /// Does the same as "git checkout" when it reads a file piece by piece. Unlike <see cref="ToWorkingTree"/>, a dollar that ends something
    /// else never starts a keyword: "$$Id$" is left as it is.
    /// </summary>
    /// <remarks>
    /// Git 2.43 loses a text such as "$Idx" if "$Id:...$" follows it. Here, it is kept.
    /// </remarks>
    /// <param name="content">The content of the repository.</param>
    /// <param name="id">Its ID.</param>
    public static ReadOnlyMemory<byte> CheckOut(ReadOnlyMemory<byte> content, ObjectId id)
    {
        ArrayBufferWriter<byte>? result = null;
        var replacement = Encoding.ASCII.GetBytes($"$Id: {id} $");
        var text = content.Span;
        var copied = 0;
        var position = 0;
        while (text[position..].IndexOf((byte)'$') is >= 0 and var offset)
        {
            var start = position + offset;
            var matched = text[start..].CommonPrefixLength(Start);
            position = start + matched;
            if (position == text.Length)
            {
                break;
            }

            // The first byte that is not the expected one is consumed too, even if it is another dollar.
            var next = text[position++];
            if (matched < StartLength || next is not ((byte)'$' or (byte)':'))
            {
                // Git also takes a null character for a part of the keyword.
                position += matched == StartLength && next == 0 && position < text.Length ? 1 : 0;
                continue;
            }

            if (next == ':')
            {
                var length = text[position..].IndexOfAny((byte)'$', (byte)'\n');
                if (length < 0)
                {
                    break;
                }

                var inside = text.Slice(position, length);
                position += length + 1;
                if (text[position - 1] == '\n' || IsForeignInCheckout(inside))
                {
                    continue;
                }
            }

            result ??= new ArrayBufferWriter<byte>(content.Length);
            Write(result, text[copied..start]);
            Write(result, replacement);
            copied = position;
        }

        if (result is null)
        {
            return content;
        }

        Write(result, text[copied..]);
        return result.WrittenMemory;
    }

    /// <summary>Whether there is a white space elsewhere than after the colon or at the end, before any null character.</summary>
    private static bool IsForeignInCheckout(ReadOnlySpan<byte> inside)
    {
        if (!inside.StartsWith((byte)' '))
        {
            return false;
        }

        var end = inside.IndexOf((byte)0);
        var rest = end < 0 ? inside[1..] : inside[1..end];
        var space = rest.IndexOfAny(" \t\r"u8);
        return space >= 0 && (space < rest.Length - 1 || end >= 0);
    }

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
