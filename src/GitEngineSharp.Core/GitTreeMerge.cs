using GitEngineSharp.Merging;

namespace GitEngineSharp;

/// <summary>The result of the merge of two trees. Nothing is written to the repository: the new objects are in <see cref="Tree"/>.</summary>
/// <remarks>The methods read the repository, which must still be open.</remarks>
public sealed class GitTreeMerge
{
    internal GitTreeMerge(
        GitRepository repository,
        GitTreeSnapshot tree,
        IReadOnlyList<GitTreeConflict> conflicts,
        IReadOnlyList<GitConflictedFile> conflictedFiles,
        IReadOnlyList<GitRelocatedFile> relocatedFiles,
        bool isRenameDetectionLimited)
    {
        Repository = repository;
        Tree = tree;
        Conflicts = conflicts;
        ConflictedFiles = conflictedFiles;
        RelocatedFiles = relocatedFiles;
        IsRenameDetectionLimited = isRenameDetectionLimited;
    }

    /// <summary>The repository, with the objects of the merge.</summary>
    internal GitRepository Repository { get; }

    /// <summary>Whether everything was merged. If not, the tree must not be used for a commit before someone has solved the conflicts.</summary>
    public bool IsClean => Conflicts.Count == 0;

    /// <summary>
    /// The merged tree, with the objects that neither side has. A commit made with it can be sent to a server that has the two merged commits. If
    /// our version is a previous merge, this also includes those of its objects that are still used. In case of conflict, this is what Git would write in the working tree: files can contain conflict markers.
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

    /// <summary>Reads a file of the merged tree. In case of conflict, it can contain conflict markers.</summary>
    /// <param name="path">The path, such as that of a <see cref="GitConflictedFile"/>.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The file, as Git stores it. For a symbolic link, this is its target.</returns>
    /// <exception cref="GitException">There is no file at this path, this is a submodule, or the file is corrupted or exceeds 1 GB.</exception>
    public GitBlob ReadFile(GitPath path, CancellationToken cancellationToken = default) =>
        new TreeLookup(Repository, TreeId).Find(path, cancellationToken) is { Mode: not (GitFileMode.Directory or GitFileMode.Submodule) } entry
            ? ReadBlob(entry.Id, cancellationToken)
            : throw new GitException($"The merged tree has no file '{UntrustedText.Neutralize(path.ToString())}'.");

    /// <summary>
    /// Reads a file from its ID: one of the merged tree, one of the versions in <see cref="ConflictedFiles"/>, which the repository does not always
    /// have, or any other one of the repository.
    /// </summary>
    /// <param name="id">The ID of the blob.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The file, as Git stores it.</returns>
    /// <exception cref="GitObjectNotFoundException">The object is not known.</exception>
    /// <exception cref="GitException">The object is not a blob, is corrupted or exceeds 1 GB.</exception>
    public GitBlob ReadBlob(ObjectId id, CancellationToken cancellationToken = default) => Repository.ReadBlob(id, cancellationToken);
}
