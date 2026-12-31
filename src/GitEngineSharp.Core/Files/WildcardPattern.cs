using System.Buffers;

namespace GitEngineSharp.Files;

/// <summary>
/// The patterns with "*", "**", "?" and "[...]" that Git uses for paths, references and conditions. The time is bounded by the product of
/// the lengths of the pattern and the text, whatever the pattern.
/// </summary>
internal sealed class WildcardPattern
{
    private readonly List<Token> _tokens = [];
    private readonly bool _isPath;
    private readonly bool _ignoreCase;
    private readonly bool _isValid;
    private readonly int _minimumLength;

    /// <param name="pattern">The pattern.</param>
    /// <param name="isPath">Whether only "**" can match a slash. Otherwise, everything can.</param>
    /// <param name="ignoreCase">Whether the case of ASCII letters is ignored.</param>
    public WildcardPattern(ReadOnlySpan<byte> pattern, bool isPath, bool ignoreCase = false)
    {
        _isPath = isPath;
        _ignoreCase = ignoreCase;
        _isValid = TryParse(pattern);
        _minimumLength = _tokens.Count(token => token.Kind is TokenKind.Byte or TokenKind.Any or TokenKind.Set);
    }

    private enum TokenKind
    {
        Byte,
        Any,
        Set,

        /// <summary>Any text without a slash.</summary>
        Name,

        /// <summary>Any text.</summary>
        Everything,

        /// <summary>The next token is optional.</summary>
        Optional,

        /// <summary>Any text that ends with a slash.</summary>
        Directories,
    }

    /// <summary>Whether the pattern matches the whole text. An invalid pattern matches nothing, as in Git.</summary>
    public bool IsMatch(ReadOnlySpan<byte> text)
    {
        // The length is a cheap test, which matters for a very long pattern.
        if (!_isValid || text.Length < _minimumLength)
        {
            return false;
        }

        // Most of the patterns end with an ordinary character, which excludes most of the texts.
        if (_tokens is [.., { Kind: TokenKind.Byte } last] && last.Value != (_ignoreCase ? ToLower(text[^1]) : text[^1]))
        {
            return false;
        }

        // Follows all the possible positions in the pattern at once. Position n means that the first n tokens have matched.
        var length = _tokens.Count + 1;
        var buffer = ArrayPool<bool>.Shared.Rent(length * 2);
        try
        {
            var current = buffer.AsSpan(0, length);
            var next = buffer.AsSpan(length, length);
            current.Clear();
            current[0] = true;
            SkipEmptyMatches(current);
            foreach (var value in text)
            {
                next.Clear();
                if (!Advance(current, next, _ignoreCase ? ToLower(value) : value))
                {
                    return false;
                }

                SkipEmptyMatches(next);
                var swap = current;
                current = next;
                next = swap;
            }

            return current[^1];
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(buffer);
        }
    }

    private static byte ToLower(byte value) => value is >= (byte)'A' and <= (byte)'Z' ? (byte)(value | 0x20) : value;

    private bool Advance(ReadOnlySpan<bool> current, Span<bool> next, byte value)
    {
        var isAlive = false;
        for (var i = 0; i < _tokens.Count; i++)
        {
            if (!current[i])
            {
                continue;
            }

            var token = _tokens[i];
            var isSlash = value == '/';
            var stays = token.Kind is TokenKind.Everything or TokenKind.Directories || (token.Kind == TokenKind.Name && !isSlash);
            var passes = token.Kind switch
            {
                TokenKind.Byte => value == token.Value,
                TokenKind.Any => !_isPath || !isSlash,
                TokenKind.Set => (!_isPath || !isSlash) && (token.Set![value >> 6] & (1UL << value)) != 0,
                TokenKind.Directories => isSlash,
                _ => false,
            };
            next[i] |= stays;
            next[i + 1] |= passes;
            isAlive |= stays || passes;
        }

        return isAlive;
    }

    private void SkipEmptyMatches(Span<bool> positions)
    {
        for (var i = 0; i < _tokens.Count; i++)
        {
            if (!positions[i])
            {
                continue;
            }

            if (_tokens[i].Kind is TokenKind.Name or TokenKind.Everything or TokenKind.Optional)
            {
                positions[i + 1] = true;
            }

            if (_tokens[i].Kind == TokenKind.Optional)
            {
                positions[i + 2] = true;
            }
        }
    }

    private bool TryParse(ReadOnlySpan<byte> pattern)
    {
        var i = 0;
        while (i < pattern.Length)
        {
            var value = pattern[i];
            switch (value)
            {
                case (byte)'\\':
                    if (++i == pattern.Length)
                    {
                        return false;
                    }

                    // The case of an escaped letter matters even if it is otherwise ignored: Git behaves this way.
                    _tokens.Add(new Token(TokenKind.Byte, pattern[i++], null));
                    break;
                case (byte)'?':
                    _tokens.Add(new Token(TokenKind.Any, 0, null));
                    i++;
                    break;
                case (byte)'*':
                    i = AddStars(pattern, i);
                    break;
                case (byte)'[':
                    if (ParseSet(pattern, ref i) is not { } set)
                    {
                        return false;
                    }

                    _tokens.Add(new Token(TokenKind.Set, 0, Pack(set)));
                    break;
                default:
                    _tokens.Add(new Token(TokenKind.Byte, _ignoreCase ? ToLower(value) : value, null));
                    i++;
                    break;
            }
        }

        return true;
    }

    private int AddStars(ReadOnlySpan<byte> pattern, int start)
    {
        var end = start;
        while (end < pattern.Length && pattern[end] == '*')
        {
            end++;
        }

        var kind = TokenKind.Everything;
        if (_isPath)
        {
            var isAlone = end - start > 1 && (start == 0 || pattern[start - 1] == '/');
            if (isAlone && end < pattern.Length && pattern[end] == '/')
            {
                end++;
                if (_tokens is [.., { Kind: TokenKind.Directories }])
                {
                    // Repeating "**/" changes nothing.
                    return end;
                }

                _tokens.Add(new Token(TokenKind.Optional, 0, null));
                kind = TokenKind.Directories;
            }
            else if (!isAlone || (end < pattern.Length && !pattern[end..].StartsWith("\\/"u8)))
            {
                kind = TokenKind.Name;
            }
        }

        _tokens.Add(new Token(kind, 0, null));
        return end;
    }

    /// <summary>Uses one bit for each byte: a hostile pattern can contain many sets.</summary>
    private static ulong[] Pack(bool[] set)
    {
        var result = new ulong[4];
        for (var value = 0; value < set.Length; value++)
        {
            result[value >> 6] |= set[value] ? 1UL << value : 0;
        }

        return result;
    }

    /// <summary>Reads "[...]" and moves after it. Returns the bytes accepted, or null if it is invalid.</summary>
    private bool[]? ParseSet(ReadOnlySpan<byte> pattern, ref int i)
    {
        var set = new bool[256];
        i++;
        var isNegated = i < pattern.Length && pattern[i] is (byte)'!' or (byte)'^';
        if (isNegated)
        {
            i++;
        }

        var isFirst = true;
        byte? previous = null;
        while (true)
        {
            if (i >= pattern.Length)
            {
                return null;
            }

            var value = pattern[i];
            if (value == ']' && !isFirst)
            {
                i++;
                break;
            }

            isFirst = false;
            if (value == '-' && previous is { } low && i + 1 < pattern.Length && pattern[i + 1] != ']')
            {
                i++;
                if (pattern[i] == '\\' && ++i == pattern.Length)
                {
                    return null;
                }

                AddRange(set, low, pattern[i++]);
                previous = null;
            }
            else if (value == '[' && i + 1 < pattern.Length && pattern[i + 1] == ':')
            {
                var end = pattern[(i + 2)..].IndexOf((byte)']');
                if (end < 0)
                {
                    return null;
                }

                if (end == 0 || pattern[i + 1 + end] != ':')
                {
                    // Not a class: an ordinary bracket.
                    set[value] = true;
                    previous = value;
                    i++;
                    continue;
                }

                if (!AddClass(set, pattern.Slice(i + 2, end - 1)))
                {
                    return null;
                }

                previous = null;
                i += end + 3;
            }
            else
            {
                if (value == '\\' && ++i == pattern.Length)
                {
                    return null;
                }

                set[pattern[i]] = true;
                previous = pattern[i++];
            }
        }

        if (isNegated)
        {
            for (var value = 0; value < set.Length; value++)
            {
                set[value] = !set[value];
            }
        }

        return set;
    }

    private void AddRange(bool[] set, byte low, byte high)
    {
        for (int value = low; value <= high; value++)
        {
            set[value] = true;
            if (_ignoreCase)
            {
                set[ToLower((byte)value)] = true;
            }
        }
    }

    private bool AddClass(bool[] set, ReadOnlySpan<byte> name)
    {
        Func<char, bool>? isMember = name switch
        {
            _ when name.SequenceEqual("alnum"u8) => char.IsAsciiLetterOrDigit,
            _ when name.SequenceEqual("alpha"u8) => char.IsAsciiLetter,
            _ when name.SequenceEqual("blank"u8) => c => c is ' ' or '\t',
            _ when name.SequenceEqual("cntrl"u8) => c => c is < ' ' or '\x7F',
            _ when name.SequenceEqual("digit"u8) => char.IsAsciiDigit,
            _ when name.SequenceEqual("graph"u8) => c => c is > ' ' and <= '~',
            _ when name.SequenceEqual("lower"u8) => char.IsAsciiLetterLower,
            _ when name.SequenceEqual("print"u8) => c => c is >= ' ' and <= '~',
            _ when name.SequenceEqual("punct"u8) => c => c is > ' ' and <= '~' && !char.IsAsciiLetterOrDigit(c),
            _ when name.SequenceEqual("space"u8) => c => c is ' ' or '\t' or '\n' or '\r',
            _ when name.SequenceEqual("upper"u8) => _ignoreCase ? char.IsAsciiLetter : char.IsAsciiLetterUpper,
            _ when name.SequenceEqual("xdigit"u8) => char.IsAsciiHexDigit,
            _ => null,
        };
        if (isMember is null)
        {
            return false;
        }

        for (var value = 0; value < 128; value++)
        {
            set[value] |= isMember((char)value);
        }

        return true;
    }

    private readonly record struct Token(TokenKind Kind, byte Value, ulong[]? Set);
}
