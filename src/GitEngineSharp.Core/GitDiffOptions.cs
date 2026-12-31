namespace GitEngineSharp;

/// <summary>Which changes to list between two versions.</summary>
public sealed class GitDiffOptions
{
    /// <summary>
    /// Files or directories, or nothing to compare everything. As in Git, a final "/" excludes files. Special characters have no meaning.
    /// A file that moved into or out of these paths is listed as added or deleted.
    /// </summary>
    public IReadOnlyCollection<GitPath> Paths { get; init; } = [];

    /// <summary>Whether to look for renamed files, and for copied ones.</summary>
    public GitRenameDetection RenameDetection
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>
    /// The part of the content, from 1 to 100 percent, that a renamed or copied file must share with the original: "git diff -M50%".
    /// With 100, only the same contents are found, and none is read.
    /// </summary>
    public int MinimumSimilarity
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            field = value;
        }
    } = 50;

    /// <summary>
    /// How many files to compare with as many others, to find renames with a changed content, or 0 for no limit: "git diff -l1000".
    /// Beyond it, these renames are not found, and <see cref="GitFileChanges.IsRenameDetectionLimited"/> tells it. The time grows with
    /// the square of this number.
    /// </summary>
    public int RenameLimit
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 1000;
}
