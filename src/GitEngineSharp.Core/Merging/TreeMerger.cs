using GitEngineSharp.Attributes;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Merging;

/// <summary>Merges trees whose common ancestor is known. What it creates is kept in memory, so that the result can be merged in turn.</summary>
/// <param name="objects">The objects of the repository, to which the merge adds what it creates.</param>
/// <param name="attributes">The attributes of the files.</param>
/// <param name="settings">The settings of the merge.</param>
/// <param name="hasPreviousMerge">Whether our tree comes from a previous merge.</param>
internal sealed class TreeMerger(MergeObjects objects, AttributeReader attributes, MergeSettings settings, bool hasPreviousMerge)
{
    /// <exception cref="GitFeatureNotSupportedException">An external program should merge a file.</exception>
    /// <exception cref="GitException">An object is missing or corrupted, or there are too many differences.</exception>
    public GitTreeMerge Merge(TreeMergeInput input, CancellationToken cancellationToken)
    {
        var report = new MergeReport();
        var table = new MergeTable(objects.Repository, input, cancellationToken);
        var files = new FileMerger(objects, attributes, settings, input);
        var renames = new RenameFinder(objects.Repository, settings, input, table, report).Find(cancellationToken);
        new RenameResolver(input, table, files, report).Resolve(renames, cancellationToken);
        var results = new EntryResolver(input, table, files, report).Resolve(cancellationToken);
        var root = new MergedTreeWriter(objects).Write(input.Ours, results, cancellationToken);
        var created = GetCreatedObjects(table, root, cancellationToken);
        return report.ToResult(
            objects.Keep(created.Select(o => o.Id).Concat(report.Versions)),
            new GitTreeSnapshot(root, [.. created.Select(ObjectSource.FromObject)], isUnchanged: root.Id == input.Ours));
    }

    /// <summary>
    /// Lists the objects of a merged tree that neither side has, each of them once. Those of a previous merge count as new, since they are not in
    /// the repository.
    /// </summary>
    private List<GitObject> GetCreatedObjects(MergeTable table, GitTree root, CancellationToken cancellationToken)
    {
        var created = new List<GitObject>();
        var seen = new HashSet<ObjectId>();
        var trees = new Stack<(byte[] Prefix, GitTree Tree)>();
        Add(new GitTreeEntry(default, GitFileMode.Directory, root.Id), []);
        while (trees.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entry in current.Tree.Entries)
            {
                Add(entry, [.. current.Prefix, .. entry.Name.Bytes]);
            }
        }

        return created;

        void Add(GitTreeEntry entry, byte[] path)
        {
            if (objects.FindCreated(entry.Id) is { } value
                && !Array.Exists(MergeSides.All, s => !(s == MergeSide.Ours && hasPreviousMerge) && table.FindOriginal(s, new GitPath(path), cancellationToken)?.Id == entry.Id)
                && seen.Add(entry.Id))
            {
                created.Add(value);
                if (value is GitTree tree)
                {
                    trees.Push((path.Length == 0 ? path : [.. path, (byte)'/'], tree));
                }
            }
        }
    }
}
