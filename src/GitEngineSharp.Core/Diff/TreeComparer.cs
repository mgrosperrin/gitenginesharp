using GitEngineSharp.Objects;

namespace GitEngineSharp.Diff;

/// <summary>Lists the files that differ between two trees. Directories that are the same are not read.</summary>
/// <param name="repository">The repository of the trees.</param>
/// <param name="maxCost">
/// How much can be read and listed, in bytes. A few kilobytes can describe billions of files: directories that contain several times
/// the same one, on several levels.
/// </param>
internal sealed class TreeComparer(GitRepository repository, long maxCost = 1024 * 1024 * 1024)
{
    /// <summary>What an item costs in memory, in addition to its path.</summary>
    private const int ItemCost = 128;

    private readonly List<GitFileChange> _changes = [];
    private readonly Stack<DirectoryPair> _directories = [];
    private long _remainingCost = maxCost;

    /// <param name="oldTree">A tree, or null for an empty one.</param>
    /// <param name="newTree">Another one.</param>
    /// <param name="paths">What to compare.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public IReadOnlyList<GitFileChange> Compare(ObjectId? oldTree, ObjectId? newTree, PathSelection paths, CancellationToken cancellationToken)
    {
        if (oldTree != newTree)
        {
            Open(default, oldTree, newTree, paths, cancellationToken);
        }

        while (_directories.TryPeek(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (directory.MoveNext(out var old, out var @new))
            {
                CompareEntries(directory, old, @new, cancellationToken);
            }
            else
            {
                _directories.Pop();
            }
        }

        return _changes.AsReadOnly();
    }

    /// <summary>Compares two entries of the same name, or handles one that is alone.</summary>
    private void CompareEntries(DirectoryPair directory, GitTreeEntry? old, GitTreeEntry? @new, CancellationToken cancellationToken)
    {
        if (old?.Id == @new?.Id && old?.Mode == @new?.Mode)
        {
            return;
        }

        // The paths can select only one of the two: "a/" designates a submodule, but not the file that replaces it.
        var (oldPaths, newPaths) = (Select(old), Select(@new));
        (old, @new) = (oldPaths is null ? null : old, newPaths is null ? null : @new);
        if ((oldPaths ?? newPaths) is not { } paths)
        {
            return;
        }

        var entry = (old ?? @new)!.Value;
        var path = Combine(directory.Path, entry.Name);
        if (entry.Mode == GitFileMode.Directory)
        {
            Open(path, old?.Id, @new?.Id, paths, cancellationToken);
        }
        else
        {
            _changes.Add(GitFileChange.Create(GetVersion(old, path), GetVersion(@new, path)));
        }

        PathSelection? Select(GitTreeEntry? value) => value is { } given ? directory.Paths.Find(given) : null;
    }

    private void Open(GitPath path, ObjectId? oldTree, ObjectId? newTree, PathSelection paths, CancellationToken cancellationToken) =>
        _directories.Push(new DirectoryPair(path, Read(oldTree, cancellationToken), Read(newTree, cancellationToken), paths));

    private IReadOnlyList<GitTreeEntry> Read(ObjectId? id, CancellationToken cancellationToken)
    {
        if (id is not { } given)
        {
            return [];
        }

        var tree = repository.ReadTree(given, cancellationToken);
        Spend(tree.Content.Length);
        return tree.Entries;
    }

    private GitPath Combine(GitPath directory, GitPath name)
    {
        Spend(directory.Bytes.Length + name.Bytes.Length + ItemCost);
        return directory.IsEmpty ? name : new GitPath((byte[])[.. directory.Bytes, (byte)'/', .. name.Bytes]);
    }

    private void Spend(int cost)
    {
        _remainingCost -= cost;
        if (_remainingCost < 0)
        {
            throw new GitException("There are too many differences between the two trees.");
        }
    }

    private static GitFileVersion? GetVersion(GitTreeEntry? entry, GitPath path) =>
        entry is { } value ? new GitFileVersion(path, value.Mode, value.Id) : null;

    /// <summary>
    /// A directory in both trees, whose entries are read together in the order of Git. In a hostile tree whose entries are not in order,
    /// a name can be found alone twice instead of once in both, as with Git.
    /// </summary>
    private sealed class DirectoryPair(
        GitPath path, IReadOnlyList<GitTreeEntry> oldEntries, IReadOnlyList<GitTreeEntry> newEntries, PathSelection paths)
    {
        private int _oldIndex;
        private int _newIndex;

        public GitPath Path { get; } = path;

        public PathSelection Paths { get; } = paths;

        public bool MoveNext(out GitTreeEntry? old, out GitTreeEntry? @new)
        {
            old = _oldIndex < oldEntries.Count ? oldEntries[_oldIndex] : null;
            @new = _newIndex < newEntries.Count ? newEntries[_newIndex] : null;
            if (old is { } x && @new is { } y)
            {
                var order = TreeFormat.CompareEntries(x, y);

                // The invalid name "a/" sorts like the directory "a", but is not one.
                order = order == 0 && x.Name != y.Name ? -1 : order;
                old = order <= 0 ? old : null;
                @new = order >= 0 ? @new : null;
            }

            _oldIndex += old is null ? 0 : 1;
            _newIndex += @new is null ? 0 : 1;
            return (old ?? @new) is not null;
        }
    }
}
