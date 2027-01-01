namespace GitEngineSharp.Merging;

/// <summary>What a merge has to tell, in addition to the merged tree.</summary>
internal sealed class MergeReport
{
    private readonly List<GitTreeConflict> _conflicts = [];
    private readonly List<GitConflictedFile> _files = [];
    private readonly List<GitRelocatedFile> _relocated = [];

    /// <summary>Whether files were not compared to find renames, because they were too many or too large.</summary>
    public bool IsRenameDetectionLimited { get; set; }

    public void Add(GitTreeConflictKind kind, GitPath path, string message) => Add(kind, path, [], message);

    public void Add(GitTreeConflictKind kind, GitPath path, IReadOnlyList<GitPath> otherPaths, string message) =>
        _conflicts.Add(new GitTreeConflict(kind, path, otherPaths, UntrustedText.Neutralize(message)));

    public void Add(GitConflictedFile file) => _files.Add(file);

    public void Add(GitRelocatedFile file) => _relocated.Add(file);

    /// <summary>The blobs that the result designates outside the merged tree.</summary>
    public IEnumerable<ObjectId> Versions => _files.SelectMany(f => new[] { f.Base, f.Ours, f.Theirs }).OfType<GitFileVersion>().Select(v => v.Id);

    /// <param name="repository">Reads the objects of the result.</param>
    /// <param name="tree">The merged tree.</param>
    public GitTreeMerge ToResult(GitRepository repository, GitTreeSnapshot tree) => new(
        repository,
        tree,
        [.. _conflicts.OrderBy(c => c.Path)],
        [.. _files.OrderBy(f => f.Path)],
        [.. _relocated.OrderBy(f => f.Path)],
        IsRenameDetectionLimited);
}
