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

    public GitTreeMerge ToResult(GitTreeSnapshot tree) => new(
        tree,
        [.. _conflicts.OrderBy(c => c.Path)],
        [.. _files.OrderBy(f => f.Path)],
        [.. _relocated.OrderBy(f => f.Path)],
        IsRenameDetectionLimited);
}
