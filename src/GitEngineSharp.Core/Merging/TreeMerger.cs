using GitEngineSharp.Attributes;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Merging;

/// <summary>Merges trees whose common ancestor is known. What it creates is kept in memory, so that the result can be merged in turn.</summary>
/// <param name="objects">The objects of the repository, to which the merge adds what it creates.</param>
/// <param name="attributes">The attributes of the files.</param>
/// <param name="options">The options of the merge.</param>
internal sealed class TreeMerger(MergeObjects objects, AttributeReader attributes, GitTreeMergeOptions options)
{
    /// <exception cref="GitFeatureNotSupportedException">An external program should merge a file.</exception>
    /// <exception cref="GitException">An object is missing or corrupted, or there are too many differences.</exception>
    public GitTreeMerge Merge(TreeMergeInput input, CancellationToken cancellationToken)
    {
        var report = new MergeReport();
        var table = new MergeTable(objects.Repository, input, cancellationToken);
        var files = new FileMerger(objects, attributes, options, input);
        var renames = new RenameFinder(objects.Repository, options, input, table, report).Find(cancellationToken);
        new RenameResolver(input, table, files, report).Resolve(renames, cancellationToken);
        var results = new EntryResolver(input, table, files, report).Resolve(cancellationToken);
        var root = new MergedTreeWriter(objects).Write(input.Ours, results, cancellationToken);
        return report.ToResult(new GitTreeSnapshot(root, GetCreatedObjects(table, root, cancellationToken), isUnchanged: root.Id == input.Ours));
    }

    /// <summary>Lists the objects of a merged tree that neither side has, each of them once.</summary>
    private List<ObjectSource> GetCreatedObjects(MergeTable table, GitTree root, CancellationToken cancellationToken)
    {
        var created = new List<ObjectSource>();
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
                && !Array.Exists(MergeSides.All, s => table.FindOriginal(s, new GitPath(path), cancellationToken)?.Id == entry.Id)
                && seen.Add(entry.Id))
            {
                created.Add(ObjectSource.FromObject(value));
                if (value is GitTree tree)
                {
                    trees.Push((path.Length == 0 ? path : [.. path, (byte)'/'], tree));
                }
            }
        }
    }
}
