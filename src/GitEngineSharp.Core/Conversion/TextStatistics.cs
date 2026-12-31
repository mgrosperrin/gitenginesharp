namespace GitEngineSharp.Conversion;

/// <summary>What Git counts in a content to guess whether it is a text, and which line endings it has.</summary>
/// <param name="CrlfCount">The line feeds that follow a carriage return.</param>
/// <param name="LfCount">The other line feeds.</param>
/// <param name="CrCount">The carriage returns that no line feed follows.</param>
/// <param name="IsBinary">Whether the content does not look like a text.</param>
internal readonly record struct TextStatistics(long CrlfCount, long LfCount, long CrCount, bool IsBinary)
{
    public static TextStatistics Measure(ReadOnlySpan<byte> content)
    {
        var counter = new TextCounter();
        counter.Append(content);
        return counter.Finish();
    }
}
