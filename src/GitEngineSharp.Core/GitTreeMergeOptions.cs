namespace GitEngineSharp;

/// <summary>
/// How to merge two trees. What is null comes from the configuration of the repository, if it is on the disk, then from the default values of Git.
/// </summary>
public sealed record GitTreeMergeOptions
{
    private static readonly GitConflictMarkers _defaultMarkers = new();

    /// <summary>
    /// The name of our version in conflict markers, usually a branch, or null for its ID. It is also added to the name of a file that must give
    /// way to a directory: "file~name".
    /// </summary>
    /// <exception cref="ArgumentException">The label is empty, or contains a line break or a NUL.</exception>
    public string? OursLabel { get; init => field = CheckLabel(value); }

    /// <summary>The name of their version, or null for its ID.</summary>
    /// <exception cref="ArgumentException">The label is empty, or contains a line break or a NUL.</exception>
    public string? TheirsLabel { get; init => field = CheckLabel(value); }

    /// <summary>
    /// The name of the common ancestor in the styles that show it. If null, it is the start of its ID, or "merged common ancestors" if there
    /// are several ones.
    /// </summary>
    /// <exception cref="ArgumentException">The label is empty, or contains a line break or a NUL.</exception>
    public string? BaseLabel { get; init => field = CheckLabel(value); }

    /// <summary>How conflicts are written in files, or null for "merge.conflictStyle", then <see cref="GitConflictStyle.Merge"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The style is unknown.</exception>
    public GitConflictStyle? ConflictStyle
    {
        get;
        init => field = value is not { } style || Enum.IsDefined(style) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The style is unknown.");
    }

    /// <summary>
    /// How to solve the conflicts inside files, like "git merge -X ours" and "git merge -X theirs", or null to report them. Other conflicts, such
    /// as a file that one side deleted and the other one changed, are reported in any case.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is neither ours nor theirs.</exception>
    public GitConflictResolution? ContentResolution
    {
        get;
        init => field = value is null or GitConflictResolution.Ours or GitConflictResolution.Theirs
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Only one of the two sides can be chosen.");
    }

    /// <summary>The differences of whitespace that do not count as a change of a line. As with <see cref="GitContentMerge"/>.</summary>
    /// <exception cref="ArgumentException">Blank lines would be ignored.</exception>
    public GitWhitespaceOptions Whitespace
    {
        get;
        init => field = value.HasFlag(GitWhitespaceOptions.IgnoreBlankLines)
            ? throw new ArgumentException("A merge cannot ignore changes of blank lines: it would lose or duplicate them.", nameof(value))
            : value;
    }

    /// <summary>
    /// Whether to look for the files that a side has renamed, in order to apply to them what the other side has changed. Null for
    /// "merge.renames", then "diff.renames", then true.
    /// </summary>
    public bool? DetectRenames { get; init; }

    /// <summary>The part of the content, from 1 to 100 percent, that a renamed file must have kept.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is out of the limits.</exception>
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
    /// How many deleted files to compare with as many added ones, or 0 for no limit. Null for "merge.renameLimit", then
    /// "diff.renameLimit", then 7,000. Beyond it, only the most obvious renames are found, and <see cref="GitTreeMerge.IsRenameDetectionLimited"/> tells it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int? RenameLimit
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value.GetValueOrDefault(), nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// What to do with files that a side has added to a directory that the other one has renamed, or null for "merge.directoryRenames", then
    /// <see cref="GitDirectoryRenameBehavior.Conflict"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is unknown.</exception>
    public GitDirectoryRenameBehavior? DirectoryRenames
    {
        get;
        init => field = value is not { } behavior || Enum.IsDefined(behavior) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>
    /// Whether two commits without any common ancestor can be merged. All that they contain is then new, and a file that both have with different
    /// contents is a conflict. By default, this is an error, since it is often a mistake.
    /// </summary>
    public bool AllowUnrelatedHistories { get; init; }

    /// <summary>
    /// What to do with the features that are not supported, or null for the options with which the repository was opened. Here, only
    /// <see cref="GitRepositoryOptions.ExternalDiffAndMergeDrivers"/> matters.
    /// </summary>
    public GitRepositoryOptions? RepositoryOptions { get; init; }

    // The rules are those of the markers. An empty label would give a file named "file~".
    private static string? CheckLabel(string? label)
    {
        _ = _defaultMarkers with { OursLabel = label };
        return label?.Length == 0 ? throw new ArgumentException("A label cannot be empty.", nameof(label)) : label;
    }
}
