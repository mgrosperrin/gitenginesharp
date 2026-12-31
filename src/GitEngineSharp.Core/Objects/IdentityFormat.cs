using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace GitEngineSharp.Objects;

/// <summary>The serialized form of an identity: "name &lt;email&gt; seconds +hhmm".</summary>
internal static class IdentityFormat
{
    private const int MaxOffset = 10_000_000;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static ReadOnlySpan<byte> WhiteSpace => " \t\r"u8;

    public static void Write(IBufferWriter<byte> writer, GitIdentity identity)
    {
        var offset = Math.Abs(identity.OffsetMinutes);
        StrictUtf8.GetBytes(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{identity.Name} <{identity.Email}> {identity.UnixTimeSeconds} {(identity.OffsetMinutes < 0 ? '-' : '+')}{offset / 60:00}{offset % 60:00}"),
            writer);
    }

    /// <summary>Reads an identity. Never fails: like Git, leaves empty what it cannot find.</summary>
    public static GitIdentity Read(ReadOnlySpan<byte> line, Encoding? encoding)
    {
        // Like Git, ignores continuation lines: they must not be copied into another commit, where they would forge headers.
        var end = line.IndexOf((byte)'\n');
        line = end < 0 ? line : line[..end];
        var start = line.IndexOf((byte)'<');
        var length = start < 0 ? -1 : line[(start + 1)..].IndexOf((byte)'>');
        if (length < 0)
        {
            return GitIdentity.Empty;
        }

        var name = GitText.Decode(line[..start].TrimEnd(WhiteSpace), encoding);
        var email = GitText.Decode(line.Slice(start + 1, length), encoding);
        var (seconds, offset) = ReadDate(line[(line.LastIndexOf((byte)'>') + 1)..]);
        return new GitIdentity(name, email, seconds, offset);
    }

    private static (long Seconds, int OffsetMinutes) ReadDate(ReadOnlySpan<byte> text)
    {
        text = text.TrimStart(WhiteSpace);
        var digits = text.IndexOfAnyExceptInRange((byte)'0', (byte)'9');
        if (digits <= 0 || !Utf8Parser.TryParse(text[..digits], out long seconds, out _))
        {
            return (0, 0);
        }

        // Git ignores a date without an offset.
        text = text[digits..].TrimStart(WhiteSpace);
        return !text.IsEmpty
            && (text[0] is (byte)'+' or (byte)'-')
            && Utf8Parser.TryParse(text, out int offset, out _)
            && offset is >= -MaxOffset and <= MaxOffset
            ? (seconds, (offset / 100 * 60) + (offset % 100))
            : (0, 0);
    }
}
