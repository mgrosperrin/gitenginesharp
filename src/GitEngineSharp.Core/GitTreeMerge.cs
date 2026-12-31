namespace GitEngineSharp;

/// <summary>The result of the merge of two trees. Nothing is written to the repository: the new objects are in <see cref="Tree"/>.</summary>
public sealed class GitTreeMerge
{
    internal GitTreeMerge(
        GitTreeSnapshot tree,
        IReadOnlyList<GitTreeConflict> conflicts,
        IReadOnlyList<GitConflictedFile> conflictedFiles,
        IReadOnlyList<GitRelocatedFile> relocatedFiles,
        bool isRenameDetectionLimited)
    {
        Tree = tree;
        Conflicts = conflicts;
        ConflictedFiles = conflictedFiles;
        RelocatedFiles = relocatedFiles;
        IsRenameDetectionLimited = isRenameDetectionLimited;
    }

    /// <summary>Whether everything was merged. If not, the tree must not be used for a commit before someone has solved the conflicts.</summary>
    public bool IsClean => Conflicts.Count == 0;

    /// <summary>
    /// The merged tree, with the objects that neither side has. A commit made with it can be sent to a server that has the two merged commits. In
    /// case of conflict, this is what Git would write in the working tree: files can contain conflict markers.
    /// </summary>
    public GitTreeSnapshot Tree { get; }

    /// <summary>The ID of the merged tree, the same as with "git merge-tree --write-tree".</summary>
    public ObjectId TreeId => Tree.Id;

    /// <summary>What needs a decision, in the order of the paths.</summary>
    public IReadOnlyList<GitTreeConflict> Conflicts { get; }

    /// <summary>
    /// The versions of the files concerned, in the order of the paths. Can be empty even if there are conflicts: some of them only concern a
    /// directory.
    /// </summary>
    public IReadOnlyList<GitConflictedFile> ConflictedFiles { get; }

    /// <summary>The files that followed a directory renamed by the other side, in the order of the paths, whether this must be confirmed or not.</summary>
    public IReadOnlyList<GitRelocatedFile> RelocatedFiles { get; }

    /// <summary>
    /// Whether some renames may not have been found, because there were too many files (see <see cref="GitTreeMergeOptions.RenameLimit"/>) or because
    /// they exceed 512 MB. What the other side changed in these files is then a conflict, or is not at the right path.
    /// </summary>
    public bool IsRenameDetectionLimited { get; }
}
