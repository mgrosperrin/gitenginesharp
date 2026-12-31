using System.Buffers;

namespace GitEngineSharp.Files;

/// <summary>
/// A pattern of paths, as in ".gitignore": without a slash, except at the end, it applies to the name of the entry in any directory.
/// Otherwise, it applies to the whole path. The caller handles comments, spaces and negation.
/// </summary>
internal sealed class PathPattern
{
    private static readonly SearchValues<byte> SpecialBytes = SearchValues.Create("*?[\\"u8);

    private readonly bool _ignoreCase;
    private readonly bool _isName;

    /// <summary>The text to find if there is no wildcard, or the end of the name for a pattern such as "*.txt".</summary>
    private readonly ReadOnlyMemory<byte> _literal;
    private readonly bool _isSuffix;
    private readonly WildcardPattern? _wildcard;

    /// <param name="pattern">The pattern. It must not change afterwards.</param>
    /// <param name="ignoreCase">Whether the case of ASCII letters is ignored, as with "core.ignoreCase".</param>
    public PathPattern(ReadOnlyMemory<byte> pattern, bool ignoreCase)
    {
        _ignoreCase = ignoreCase;
        if (pattern.Span.EndsWith("/"u8))
        {
            IsDirectoryOnly = true;
            pattern = pattern[..^1];
        }

        _isName = !pattern.Span.Contains((byte)'/');
        if (pattern.Span.StartsWith("/"u8))
        {
            pattern = pattern[1..];
        }

        _isSuffix = _isName && pattern.Span.StartsWith("*"u8) && !pattern.Span[1..].ContainsAny(SpecialBytes);
        if (_isSuffix || !pattern.Span.ContainsAny(SpecialBytes))
        {
            _literal = _isSuffix ? pattern[1..] : pattern;
        }
        else
        {
            _wildcard = new WildcardPattern(pattern.Span, isPath: !_isName, ignoreCase);
        }
    }

    /// <summary>Whether the pattern ends with a slash: it only matches directories.</summary>
    public bool IsDirectoryOnly { get; }

    /// <summary>Whether the pattern matches an entry.</summary>
    /// <param name="path">The path, relative to the directory to which the pattern applies, without a slash at the end.</param>
    /// <param name="isDirectory">Whether the entry is a directory. A symbolic link is not one.</param>
    public bool IsMatch(ReadOnlySpan<byte> path, bool isDirectory)
    {
        if (IsDirectoryOnly && !isDirectory)
        {
            return false;
        }

        var text = _isName ? path[(path.LastIndexOf((byte)'/') + 1)..] : path;
        if (_wildcard is not null)
        {
            return _wildcard.IsMatch(text);
        }

        var literal = _literal.Span;
        if (text.Length < literal.Length || (!_isSuffix && text.Length != literal.Length))
        {
            return false;
        }

        text = text[^literal.Length..];
        return _ignoreCase ? EqualsIgnoreCase(text, literal) : text.SequenceEqual(literal);
    }

    /// <summary>Compares bytes, which are not necessarily ASCII or valid UTF-8.</summary>
    private static bool EqualsIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        for (var i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i] && (!char.IsAsciiLetter((char)left[i]) || (left[i] ^ right[i]) != 0x20))
            {
                return false;
            }
        }

        return true;
    }
}
