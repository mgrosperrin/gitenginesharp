namespace GitEngineSharp;

/// <summary>What happened when files were added to the index.</summary>
public sealed record GitAddResult
{
    internal GitAddResult(IReadOnlyList<string> warnings) => Warnings = warnings;

    /// <summary>
    /// What Git would report without failing: files whose line endings would not be the same after a checkout. To make it an error, or to hide it,
    /// use the setting "core.safecrlf".
    /// </summary>
    public IReadOnlyList<string> Warnings { get; }
}
