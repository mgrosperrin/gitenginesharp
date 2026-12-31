namespace GitEngineSharp.WorkingTree;

/// <summary>The result of the comparison of a file with the content that its entry has.</summary>
internal enum ContentComparison
{
    Different,

    Same,

    /// <summary>The same, but only because the options ignore the filter of the file. Git could find a difference.</summary>
    SameWithoutFilter,
}
