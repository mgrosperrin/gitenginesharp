using GitEngineSharp.Files;

namespace GitEngineSharp.Ignoring;

/// <summary>A line of a file such as ".gitignore".</summary>
internal sealed class IgnoreRule
{
    private readonly ReadOnlyMemory<byte> _text;
    private readonly PathPattern _pattern;

    /// <param name="source">See <see cref="Source"/>.</param>
    /// <param name="line">See <see cref="Line"/>.</param>
    /// <param name="text">See <see cref="Text"/>. It must not change afterwards.</param>
    /// <param name="ignoreCase">Whether the case of ASCII letters is ignored.</param>
    public IgnoreRule(string source, int line, ReadOnlyMemory<byte> text, bool ignoreCase)
    {
        Source = source;
        Line = line;
        _text = text;
        IsNegated = text.Span.StartsWith("!"u8);
        _pattern = new PathPattern(IsNegated ? text[1..] : text, ignoreCase);
    }

    /// <summary>The file: relative to the working tree, with "/", for a ".gitignore" file. Otherwise, the path as it was configured.</summary>
    public string Source { get; }

    /// <summary>The number of the line, starting from 1.</summary>
    public int Line { get; }

    /// <summary>The line without the spaces at its end.</summary>
    public ReadOnlySpan<byte> Text => _text.Span;

    /// <summary>Whether the rule starts with "!": what it matches is not ignored.</summary>
    public bool IsNegated { get; }

    /// <summary>Whether the rule applies to an entry.</summary>
    /// <param name="path">The path, relative to the directory of the file.</param>
    /// <param name="isDirectory">Whether the entry is a directory.</param>
    public bool IsMatch(ReadOnlySpan<byte> path, bool isDirectory) => _pattern.IsMatch(path, isDirectory);
}
