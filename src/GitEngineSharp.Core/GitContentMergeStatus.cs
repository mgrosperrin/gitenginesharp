namespace GitEngineSharp;

/// <summary>The result of the merge of a content.</summary>
public enum GitContentMergeStatus
{
    /// <summary>One of the contents is binary: there is nothing to merge line by line, and one of the versions must be chosen.</summary>
    Binary,

    /// <summary>Both sides changed the same lines, or lines that touch each other, in different ways.</summary>
    Conflicts,

    /// <summary>The changes of both sides are combined.</summary>
    Merged,
}
