using System.Buffers;
using System.Text;

namespace GitEngineSharp.Objects;

/// <summary>Decodes the texts of commits and tags without ever losing a byte silently.</summary>
internal static class GitText
{
    /// <summary>Refuses invalid Unicode, which would be written as something else.</summary>
    public static UTF8Encoding StrictUtf8 { get; } = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Finds a declared encoding. Those that are unknown or do not extend ASCII give UTF-8.</summary>
    public static Encoding GetEncoding(string name)
    {
        try
        {
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                ?? Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            const string Sample = "tree <a@b> +0\n";
            return encoding.GetBytes(Sample).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(Sample)) ? encoding : StrictUtf8;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return StrictUtf8;
        }
    }

    /// <summary>Checks the message of a new object, and adds a final line feed as Git does.</summary>
    public static string PrepareMessage(string message, string parameterName) =>
        message.Contains('\0', StringComparison.Ordinal) ? throw new ArgumentException("The message contains NUL.", parameterName)
        : message.Length > 0 && !message.EndsWith('\n') ? message + '\n'
        : message;

    /// <summary>Decodes a text. If the bytes are invalid, each of them gives the Latin-1 character of the same value.</summary>
    public static string Decode(ReadOnlySpan<byte> text, Encoding? encoding)
    {
        try
        {
            return (encoding ?? StrictUtf8).GetString(text);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(text);
        }
    }

    /// <summary>
    /// Makes a text valid in UTF-8, as Git does when it writes a commit: each byte that is not valid becomes the Latin-1 character of the same
    /// value. Git also refuses the code points that Unicode reserves for internal use, such as U+FFFE.
    /// </summary>
    public static byte[] RepairUtf8(ReadOnlySpan<byte> text)
    {
        var writer = new ArrayBufferWriter<byte>(text.Length + 1);
        while (!text.IsEmpty)
        {
            var isValid = Rune.DecodeFromUtf8(text, out var rune, out var length) == OperationStatus.Done && !IsReserved(rune.Value);
            if (!isValid)
            {
                (rune, length) = (new Rune((char)text[0]), 1);
            }

            writer.Advance(rune.EncodeToUtf8(writer.GetSpan(4)));
            text = text[length..];
        }

        return writer.WrittenSpan.ToArray();
    }

    private static bool IsReserved(int value) => (value & 0xFFFE) == 0xFFFE || value is >= 0xFDD0 and <= 0xFDEF;
}
