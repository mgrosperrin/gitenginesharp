namespace GitEngineSharp;

/// <summary>A range of lines of the old content that is replaced by a range of lines of the new content.</summary>
/// <param name="OldStart">The first line in the old content, counted from 0. If no line is removed, the line before which others are added.</param>
/// <param name="OldCount">The number of removed lines.</param>
/// <param name="NewStart">The first line in the new content, counted from 0. If no line is added, the line before which others were removed.</param>
/// <param name="NewCount">The number of added lines.</param>
public readonly record struct GitLineChange(int OldStart, int OldCount, int NewStart, int NewCount)
{
    /// <summary>The line of the old content that follows the change.</summary>
    internal int OldEnd => OldStart + OldCount;

    /// <summary>The line of the new content that follows the change.</summary>
    internal int NewEnd => NewStart + NewCount;
}
