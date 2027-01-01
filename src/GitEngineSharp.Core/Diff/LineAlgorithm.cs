namespace GitEngineSharp.Diff;

/// <summary>How to find the lines that two contents have in common. The results only differ if some lines are repeated.</summary>
internal enum LineAlgorithm
{
    /// <summary>The fewest changes. Git uses it by default to show differences, and in "git merge-file".</summary>
    Shortest,

    /// <summary>The rarest lines first, which avoids matching braces or blank lines by chance. Git uses it to merge trees.</summary>
    Histogram,
}
