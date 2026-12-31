namespace GitEngineSharp;

/// <summary>Differences of whitespace that a comparison ignores, as the options of "git diff" do.</summary>
/// <remarks>
/// Whitespace is a space, a tab, a carriage return or a line feed. Except with <see cref="IgnoreBlankLines"/> alone,
/// a line feed missing at the end of a content is ignored too.
/// </remarks>
[Flags]
public enum GitWhitespaceOptions
{
    /// <summary>Every byte counts.</summary>
    None = 0,

    /// <summary>Ignores a carriage return just before a line feed. Same as "--ignore-cr-at-eol".</summary>
    IgnoreCarriageReturnAtEndOfLine = 1,

    /// <summary>Ignores whitespace at the end of lines. Same as "--ignore-space-at-eol".</summary>
    IgnoreAtEndOfLine = 2,

    /// <summary>
    /// Ignores whitespace at the end of lines, and the length and nature of other whitespace. Same as "-b".
    /// </summary>
    IgnoreAmount = 4,

    /// <summary>Ignores all whitespace, even where only one of the lines has some. Same as "-w".</summary>
    IgnoreAll = 8,

    /// <summary>
    /// Ignores changes that only add or remove blank lines. Same as "--ignore-blank-lines".
    /// They are still written when they are among the context lines of another change.
    /// With another option, lines that only have whitespace are blank too.
    /// </summary>
    IgnoreBlankLines = 16,
}
