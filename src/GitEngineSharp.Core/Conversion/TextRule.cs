namespace GitEngineSharp.Conversion;

/// <summary>What the attributes "text", "eol" and "crlf" say together about a file.</summary>
internal enum TextRule
{
    /// <summary>The configuration decides.</summary>
    Unspecified,

    /// <summary>"-text".</summary>
    Binary,

    /// <summary>"text".</summary>
    Text,

    /// <summary>"text eol=lf".</summary>
    TextLf,

    /// <summary>"text eol=crlf".</summary>
    TextCrlf,

    /// <summary>"text=auto".</summary>
    Auto,

    /// <summary>"text=auto eol=lf".</summary>
    AutoLf,

    /// <summary>"text=auto eol=crlf".</summary>
    AutoCrlf,
}
