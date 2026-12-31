namespace GitEngineSharp;

/// <summary>What is written for a conflict, as the setting "merge.conflictStyle" selects.</summary>
public enum GitConflictStyle
{
    /// <summary>
    /// The two versions, reduced to what differs. A conflict can be written as several ones, and close ones as a single one.
    /// This is the default style.
    /// </summary>
    Merge,

    /// <summary>The two versions in full, and what they come from.</summary>
    Diff3,

    /// <summary>
    /// Same as <see cref="Diff3"/>, but the lines that both versions have in common at the start and at the end are written
    /// outside of the conflict.
    /// </summary>
    ZealousDiff3,
}
