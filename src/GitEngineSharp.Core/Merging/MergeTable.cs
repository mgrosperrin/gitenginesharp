using System.Diagnostics.CodeAnalysis;
using GitEngineSharp.Diff;

namespace GitEngineSharp.Merging;

/// <summary>The paths that at least one side has changed. For the others, the three versions are the same.</summary>
internal sealed class MergeTable
{
    private readonly Dictionary<GitPath, MergeEntry> _entries = [];
    private readonly IReadOnlyList<GitFileChange>[] _changes;
    private readonly TreeLookup _base;
    private readonly TreeLookup[] _trees;

    /// <param name="repository">The repository of the trees.</param>
    /// <param name="input">The trees.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitException">There are too many differences.</exception>
    public MergeTable(GitRepository repository, TreeMergeInput input, CancellationToken cancellationToken)
    {
        _base = new TreeLookup(repository, input.Base);
        _trees = [new TreeLookup(repository, input.Ours), new TreeLookup(repository, input.Theirs)];
        _changes =
        [
            new TreeComparer(repository).Compare(input.Base, input.Ours, PathSelection.All, cancellationToken),
            new TreeComparer(repository).Compare(input.Base, input.Theirs, PathSelection.All, cancellationToken),
        ];
        foreach (var side in MergeSides.All)
        {
            foreach (var change in GetChanges(side))
            {
                if (!_entries.TryGetValue(change.Path, out var entry))
                {
                    entry = new MergeEntry(change.Path) { Base = change.Old, [side.GetOther()] = change.Old };
                    _entries.Add(change.Path, entry);
                }

                entry[side] = change.New;
            }
        }
    }

    public IReadOnlyCollection<MergeEntry> Entries => _entries.Values;

    public MergeEntry this[GitPath path] => _entries[path];

    /// <summary>What a side has changed since the common ancestor, without looking for renames.</summary>
    public IReadOnlyList<GitFileChange> GetChanges(MergeSide side) => _changes[(int)side];

    public bool TryGet(GitPath path, [NotNullWhen(true)] out MergeEntry? entry) => _entries.TryGetValue(path, out entry);

    /// <summary>What the tree of a side has at a path, whatever was moved since.</summary>
    public GitTreeEntry? FindOriginal(MergeSide side, GitPath path, CancellationToken cancellationToken) =>
        _trees[(int)side].Find(path, cancellationToken);

    /// <summary>Whether a side has changed nothing in one of the directories that contain a file, or never had this directory.</summary>
    public bool IsInUnchangedDirectory(MergeSide side, GitPath path, CancellationToken cancellationToken) =>
        DirectoryRenames.GetSelfAndAbove(path.GetDirectory()).Any(
            d => _base.Find(d, cancellationToken)?.Id == FindOriginal(side, d, cancellationToken)?.Id);

    public MergeEntry GetOrAdd(GitPath path)
    {
        if (!_entries.TryGetValue(path, out var entry))
        {
            _entries.Add(path, entry = new MergeEntry(path));
        }

        return entry;
    }
}
