namespace GitEngineSharp;

/// <summary>How to add files to the index.</summary>
public sealed record GitAddOptions
{
    /// <summary>Whether to add the ignored files too, like "git add --force". Otherwise, giving the path of one of them is an error.</summary>
    public bool IncludesIgnoredFiles { get; init; }
}
