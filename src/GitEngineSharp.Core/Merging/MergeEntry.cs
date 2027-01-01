namespace GitEngineSharp.Merging;

/// <summary>What the merged versions have at a path. Renames move versions from an entry to another one.</summary>
/// <param name="path">The path.</param>
internal sealed class MergeEntry(GitPath path)
{
    private GitFileVersion? _ours;
    private GitFileVersion? _theirs;

    public GitPath Path { get; } = path;

    /// <summary>The version of the common ancestor. The path of a version is the original one.</summary>
    public GitFileVersion? Base { get; set; }

    /// <summary>
    /// Whether there is a conflict about the path itself, whatever the content. The versions are then reported even if the content is merged.
    /// </summary>
    public bool HasPathConflict { get; set; }

    /// <summary>
    /// Whether this is a file that a side has renamed, and that the other one has replaced at its old path by something of another type. This is
    /// a conflict even if the renamed file has the same content.
    /// </summary>
    public bool IsReplaced { get; set; }

    public GitFileVersion? this[MergeSide side]
    {
        get => side == MergeSide.Ours ? _ours : _theirs;
        set => (_ours, _theirs) = side == MergeSide.Ours ? (value, _theirs) : (_ours, value);
    }

    public GitConflictedFile ToConflictedFile(GitPath path) => new(path, Base, _ours, _theirs);
}
