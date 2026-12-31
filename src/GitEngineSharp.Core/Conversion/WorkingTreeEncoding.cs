using System.Buffers;
using System.Globalization;
using System.Text;

namespace GitEngineSharp.Conversion;

/// <summary>
/// The attribute "working-tree-encoding": UTF-8 in the repository, another encoding in the working tree.
/// </summary>
/// <remarks>
/// Git uses the "iconv" library. Only the encodings for which .NET gives the same result are available. This excludes SHIFT-JIS, EUC-JP,
/// EUC-KR, BIG5, GB2312 and GB18030, of which .NET has variants: the same file would otherwise not have the same ID as with Git.
/// In CP932, 398 sequences of bytes are second codes of characters that have another one: .NET refuses them, and so does this class.
/// Where the libraries of the systems differ, for instance for a second byte order mark, this class does the same as on Linux.
/// </remarks>
internal sealed class WorkingTreeEncoding
{
    private const int BufferSize = 64 * 1024;
    private const int JapaneseCodePage = 932;

    // Code pages that are the same as in "iconv", under the names "CP...".
    private static readonly HashSet<int> CodePages =
    [
        437, 737, 775, 850, 852, 855, 857, 858, 860, 861, 862, 863, 865, 866, 869, 874, 932, 936, 949,
        1250, 1251, 1252, 1253, 1254, 1256, 1257,
    ];

    // Those that "iconv" also knows under other names. Its "IBM932" is not CP932.
    private static readonly HashSet<int> IbmCodePages = [437, 775, 850, 852, 855, 857, 858, 860, 861, 862, 863, 865, 866, 869, 874];
    private static readonly HashSet<int> WindowsCodePages = [874, 936, 1250, 1251, 1252, 1253, 1254, 1256, 1257];

    private static readonly HashSet<int> IsoParts = [1, 2, 3, 4, 5, 6, 9, 13, 15];

    // Characters that "iconv" writes like others in CP932, and that .NET refuses.
    private static readonly (char Character, char Replacement)[] JapaneseReplacements =
    [
        ('\u00A2', '\uFFE0'), ('\u00A3', '\uFFE1'), ('\u00A5', '\\'), ('\u00AC', '\uFFE2'), ('\u2014', '\u2015'), ('\u2016', '\u2225'),
        ('\u203E', '~'), ('\u2212', '\uFF0D'), ('\u301C', '\uFF5E'),
    ];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _name;
    private readonly Encoding _encoding;
    private readonly byte[] _writtenMark;
    private readonly MarkRule _markRule;

    private WorkingTreeEncoding(string name, Encoding encoding, byte[]? writtenMark = null, MarkRule markRule = MarkRule.None)
    {
        _name = name;
        _encoding = encoding;
        _writtenMark = writtenMark ?? [];
        _markRule = markRule;
    }

    private enum MarkRule
    {
        /// <summary>A byte order mark has no special meaning.</summary>
        None,

        Forbidden,
        Optional,
        Required,

        /// <summary>Git can only write this encoding.</summary>
        Unreadable,
    }

    /// <summary>Whether a file in this encoding can be added. Git fails for UTF-16BE-BOM, that it can only write.</summary>
    public bool CanRead => _markRule != MarkRule.Unreadable;

    /// <summary>
    /// The byte order that "iconv" chooses when the name does not give it: the one of the processor for the GNU C library, and the most
    /// significant byte first elsewhere.
    /// </summary>
    private static bool IsBigEndianByDefault =>
        !BitConverter.IsLittleEndian
        || !OperatingSystem.IsLinux()
        || (AppContext.GetData("RUNTIME_IDENTIFIER") is string system && system.Contains("musl", StringComparison.Ordinal));

    /// <summary>Whether a name is one of those of UTF-8: there is nothing to convert.</summary>
    public static bool IsUtf8(string name) => GetUnicodeName(name) == "8";

    /// <summary>Finds an encoding, or returns null if it is not available.</summary>
    /// <param name="name">The value of the attribute. The case does not matter.</param>
    public static WorkingTreeEncoding? Find(string name)
    {
        if (GetUnicodeName(name) is { } unicode)
        {
            return unicode switch
            {
                "16" => CreateUnicode(is32: false, IsBigEndianByDefault, isMarkWritten: true, MarkRule.Required),
                "16LE" => CreateUnicode(is32: false, isBigEndian: false, isMarkWritten: false, MarkRule.Forbidden),
                "16BE" => CreateUnicode(is32: false, isBigEndian: true, isMarkWritten: false, MarkRule.Forbidden),
                "16LE-BOM" => CreateUnicode(is32: false, isBigEndian: false, isMarkWritten: true, MarkRule.Optional),
                "16BE-BOM" => CreateUnicode(is32: false, isBigEndian: true, isMarkWritten: true, MarkRule.Unreadable),
                "32" => CreateUnicode(is32: true, IsBigEndianByDefault, isMarkWritten: true, MarkRule.Required),
                "32LE" => CreateUnicode(is32: true, isBigEndian: false, isMarkWritten: false, MarkRule.Forbidden),
                "32BE" => CreateUnicode(is32: true, isBigEndian: true, isMarkWritten: false, MarkRule.Forbidden),
                _ => null,
            };
        }

        if (GetCodePage(name.ToUpperInvariant()) is not { } codePage)
        {
            return null;
        }

        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
            ?? Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        return new WorkingTreeEncoding(name, encoding);

        WorkingTreeEncoding CreateUnicode(bool is32, bool isBigEndian, bool isMarkWritten, MarkRule rule)
        {
            Encoding value = is32
                ? new UTF32Encoding(isBigEndian, byteOrderMark: true, throwOnInvalidCharacters: true)
                : new UnicodeEncoding(isBigEndian, byteOrderMark: true, throwOnInvalidBytes: true);
            return new WorkingTreeEncoding(name, value, isMarkWritten ? value.GetPreamble() : null, rule);
        }
    }

    /// <summary>Converts a file to UTF-8.</summary>
    /// <exception cref="GitInvalidDataException">The content is not valid in this encoding.</exception>
    public ReadOnlyMemory<byte> ToRepository(ReadOnlyMemory<byte> content)
    {
        var encoding = _encoding;
        var start = 0;
        if (_markRule != MarkRule.None)
        {
            var is32 = _encoding is UTF32Encoding;
            var hasBig = content.Span.StartsWith(is32 ? [0, 0, 0xFE, 0xFF] : [0xFE, 0xFF]);
            var hasLittle = content.Span.StartsWith(is32 ? [0xFF, 0xFE, 0, 0] : [0xFF, 0xFE]);
            if (_markRule == MarkRule.Forbidden && (hasBig || hasLittle))
            {
                throw new GitInvalidDataException($"It starts with a byte order mark, which {Shown} forbids.");
            }

            if (_markRule == MarkRule.Required && !hasBig && !hasLittle)
            {
                throw new GitInvalidDataException($"It does not start with a byte order mark, which {Shown} requires.");
            }

            if (_markRule is MarkRule.Required or MarkRule.Optional && (hasBig || hasLittle))
            {
                start = is32 ? 4 : 2;
                encoding = is32 ? new UTF32Encoding(hasBig, false, true) : new UnicodeEncoding(hasBig, false, true);
            }
            else if (_markRule == MarkRule.Optional && IsBigEndianByDefault)
            {
                encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
            }
        }

        return Convert(content.Span[start..], encoding, Utf8, [])
            ?? throw new GitInvalidDataException($"It is not valid in the encoding {Shown}.");
    }

    /// <summary>Converts a file from UTF-8. Returns null if it is not valid, or if the encoding lacks a character.</summary>
    public ReadOnlyMemory<byte>? ToWorkingTree(ReadOnlyMemory<byte> content) => Convert(content.Span, Utf8, _encoding, _writtenMark);

    private string Shown => UntrustedText.Neutralize(_name);

    private static string? GetUnicodeName(string name)
    {
        if (!name.StartsWith("UTF", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = name[3..].ToUpperInvariant();
        return rest.StartsWith('-') ? rest[1..] : rest;
    }

    private static int? GetCodePage(string name)
    {
        const int FirstIso = 28590;
        switch (name)
        {
            case "ASCII" or "US-ASCII":
                return 20127;
            case "LATIN1" or "LATIN-1":
                return FirstIso + 1;
            case "KOI8-R":
                return 20866;
            case "GBK":
                return 936;
        }

        foreach (var prefix in new[] { "ISO-8859-", "ISO8859-", "ISO_8859-" })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return GetNumber(prefix) is { } part && IsoParts.Contains(part) ? FirstIso + part : null;
            }
        }

        foreach (var (prefix, codePages) in new[] { ("CP", CodePages), ("WINDOWS-", WindowsCodePages), ("IBM", IbmCodePages) })
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return GetNumber(prefix) is { } codePage && codePages.Contains(codePage) ? codePage : null;
            }
        }

        return null;

        int? GetNumber(string prefix) =>
            int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private static ReadOnlyMemory<byte>? Convert(ReadOnlySpan<byte> content, Encoding source, Encoding target, ReadOnlySpan<byte> mark)
    {
        var decoder = source.GetDecoder();
        var encoder = target.GetEncoder();
        var characters = ArrayPool<char>.Shared.Rent(BufferSize);
        var result = new ArrayBufferWriter<byte>(content.Length + mark.Length + 1);
        try
        {
            result.Write(mark);
            bool isDecoded;
            do
            {
                decoder.Convert(content, characters, flush: true, out var read, out var count, out isDecoded);
                content = content[read..];
                if (HasInvalidByte(characters.AsSpan(0, count), source, target))
                {
                    return null;
                }

                if (target.CodePage == JapaneseCodePage)
                {
                    foreach (var (character, replacement) in JapaneseReplacements)
                    {
                        characters.AsSpan(0, count).Replace(character, replacement);
                    }
                }

                var maximum = target.GetMaxByteCount(count);
                if (maximum > Array.MaxLength - result.WrittenCount)
                {
                    throw new GitException("The content is too large to convert its encoding.");
                }

                encoder.Convert(characters.AsSpan(0, count), result.GetSpan(maximum), flush: isDecoded, out _, out var written, out _);
                result.Advance(written);
            }
            while (!isDecoded);
            return result.WrittenMemory;
        }
        catch (Exception e) when (e is DecoderFallbackException or EncoderFallbackException)
        {
            return null;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(characters);
        }
    }

    /// <summary>
    /// Whether a text has characters that .NET uses for the bytes that a code page does not define: a private character, or a control
    /// character outside the ISO standards. "iconv" refuses these bytes.
    /// </summary>
    private static bool HasInvalidByte(ReadOnlySpan<char> text, Encoding source, Encoding target)
    {
        var encoding = source is UTF8Encoding ? target : source;
        if (encoding is UnicodeEncoding or UTF32Encoding)
        {
            return false;
        }

        // CP932 has places for the first private characters.
        const int FirstStandard = 20000;
        return text.ContainsAnyInRange(encoding.CodePage == JapaneseCodePage ? '\uE758' : '\uE000', '\uF8FF')
            || (encoding.CodePage < FirstStandard && text.ContainsAnyInRange('\u0080', '\u009F'));
    }
}
