using GitEngineSharp.History;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Repositories;

/// <summary>Finds what a server lacks to have a commit with all its history. For a single use.</summary>
/// <param name="store">The objects of the repository.</param>
internal sealed class ObjectSelector(IObjectStore store)
{
    private readonly List<ObjectId> _commits = [];
    private readonly List<ObjectId> _trees = [];
    private readonly List<ObjectId> _blobs = [];
    private readonly HashSet<ObjectId> _found = [];

    /// <summary>
    /// Selects the commits that the server lacks, with the directories and files that differ from those of their parents. Contents are only
    /// read when the result is enumerated, one at a time.
    /// </summary>
    /// <param name="tip">The commit.</param>
    /// <param name="known">Commits that the server has, with all that they need.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitObjectNotFoundException">An object is missing.</exception>
    /// <exception cref="GitTruncatedHistoryException">The server needs commits that the repository does not have.</exception>
    /// <exception cref="GitException">An object is corrupted.</exception>
    public IReadOnlyCollection<ObjectSource> Select(ObjectId tip, IReadOnlyCollection<ObjectId> known, CancellationToken cancellationToken)
    {
        var graph = new CommitGraph(store);

        // If the history that is common with the server is truncated, this changes nothing.
        var options = new GitHistoryOptions { Excluded = known, AllowTruncatedHistory = true };
        _commits.AddRange(new HistoryWalker(graph, [tip], options, cancellationToken).Walk(cancellationToken));
        foreach (var id in _commits)
        {
            var commit = graph.Get(id, cancellationToken);
            if (commit.IsTruncated)
            {
                throw new GitTruncatedHistoryException(
                    "The server lacks commits that are not in the repository either, because its history is truncated. Fetch more history.");
            }

            AddTree(commit.TreeId, [.. commit.ParentIds.Select(p => graph.Get(p, cancellationToken).TreeId)], cancellationToken);
        }

        return new Selection(store, [.. _commits, .. _trees, .. _blobs]);
    }

    /// <summary>Adds what is in a directory but not in the same directory of the parents, which the server has or will receive.</summary>
    private void AddTree(ObjectId tree, ObjectId[] parents, CancellationToken cancellationToken)
    {
        var remaining = new Stack<(ObjectId Tree, ObjectId[] Parents)>([(tree, parents)]);
        while (remaining.TryPop(out var item))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Parents.Contains(item.Tree) || !_found.Add(item.Tree))
            {
                continue;
            }

            _trees.Add(item.Tree);
            var entries = ReadTree(item.Tree, cancellationToken);
            var known = new HashSet<ObjectId>();
            var directories = new Dictionary<GitPath, List<ObjectId>>();
            foreach (var entry in item.Parents.Distinct().SelectMany(p => ReadTree(p, cancellationToken)))
            {
                known.Add(entry.Id);
                if (entry.Mode == GitFileMode.Directory)
                {
                    if (!directories.TryGetValue(entry.Name, out var ids))
                    {
                        directories.Add(entry.Name, ids = []);
                    }

                    ids.Add(entry.Id);
                }
            }

            // The commit of a submodule belongs to another repository.
            foreach (var entry in entries.Where(e => e.Mode != GitFileMode.Submodule && !known.Contains(e.Id)))
            {
                if (entry.Mode == GitFileMode.Directory)
                {
                    remaining.Push((entry.Id, directories.TryGetValue(entry.Name, out var ids) ? [.. ids] : []));
                }
                else if (_found.Add(entry.Id))
                {
                    CheckBlob(entry.Id);
                    _blobs.Add(entry.Id);
                }
            }
        }
    }

    private GitTreeEntry[] ReadTree(ObjectId id, CancellationToken cancellationToken)
    {
        var (type, content) = store.Read(id, cancellationToken) ?? throw new GitObjectNotFoundException(id);
        return type == GitObjectType.Tree
            ? TreeFormat.Read(content, store.Algorithm)
            : throw new GitInvalidDataException($"The object {id} is of type {type}, not Tree.");
    }

    private void CheckBlob(ObjectId id)
    {
        var type = store.FindType(id) ?? throw new GitObjectNotFoundException(id);
        if (type != GitObjectType.Blob)
        {
            throw new GitInvalidDataException($"The object {id} is of type {type}, not Blob.");
        }
    }

    /// <summary>Reads the objects one after the other.</summary>
    private sealed class Selection(IObjectStore store, IReadOnlyList<ObjectId> ids) : IReadOnlyCollection<ObjectSource>
    {
        public int Count => ids.Count;

        public IEnumerator<ObjectSource> GetEnumerator()
        {
            foreach (var id in ids)
            {
                var (type, content) = store.Read(id, CancellationToken.None) ?? throw new GitObjectNotFoundException(id);
                yield return ObjectSource.FromContent(id, type, content);
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
