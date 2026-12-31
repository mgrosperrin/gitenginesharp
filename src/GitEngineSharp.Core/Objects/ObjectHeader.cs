using System.Buffers.Text;
using GitEngineSharp.Hashing;

namespace GitEngineSharp.Objects;

/// <summary>The "type size NUL" prefix that Git hashes before the content of an object.</summary>
internal static class ObjectHeader
{
    /// <summary>The longest type, a space, the 19 digits of a <see cref="long"/> and NUL.</summary>
    public const int MaxLength = 6 + 1 + 19 + 1;

    public static int Write(Span<byte> destination, GitObjectType type, long size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        var name = GetName(type);
        name.CopyTo(destination);
        var length = name.Length;
        destination[length++] = (byte)' ';
        if (!Utf8Formatter.TryFormat(size, destination[length..^1], out var written))
        {
            throw new ArgumentException("The destination is too small.", nameof(destination));
        }

        length += written;
        destination[length++] = 0;
        return length;
    }

    public static ObjectId ComputeId(GitObjectType type, ReadOnlySpan<byte> content, GitHashAlgorithm algorithm)
    {
        using var hasher = new ObjectHasher(algorithm);
        Append(hasher, type, content.Length);
        hasher.Append(content);
        return hasher.Finish();
    }

    /// <summary>Starts the ID of an object. The content must be appended next.</summary>
    public static void Append(ObjectHasher hasher, GitObjectType type, long size)
    {
        Span<byte> header = stackalloc byte[MaxLength];
        hasher.Append(header[..Write(header, type, size)]);
    }

    /// <summary>Reads a header.</summary>
    /// <param name="header">The header, without the final NUL.</param>
    /// <returns>The type and the size, or null if the header is malformed.</returns>
    public static (GitObjectType Type, long Size)? Read(ReadOnlySpan<byte> header)
    {
        var space = header.IndexOf((byte)' ');
        if (space < 0 || FindType(header[..space]) is not { } type)
        {
            return null;
        }

        var digits = header[(space + 1)..];
        var isValid = Utf8Parser.TryParse(digits, out long size, out var consumed)
            && consumed == digits.Length
            && char.IsAsciiDigit((char)digits[0])
            && (digits[0] != '0' || digits.Length == 1);
        return isValid ? (type, size) : null;
    }

    /// <summary>The name of a type in serialized objects.</summary>
    public static ReadOnlySpan<byte> GetName(GitObjectType type) => type switch
    {
        GitObjectType.Commit => "commit"u8,
        GitObjectType.Tree => "tree"u8,
        GitObjectType.Blob => "blob"u8,
        GitObjectType.Tag => "tag"u8,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static GitObjectType? FindType(ReadOnlySpan<byte> name)
    {
        foreach (var type in (ReadOnlySpan<GitObjectType>)[GitObjectType.Commit, GitObjectType.Tree, GitObjectType.Blob, GitObjectType.Tag])
        {
            if (name.SequenceEqual(GetName(type)))
            {
                return type;
            }
        }

        return null;
    }
}
