using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.History;

/// <summary>Compares some files or directories between two trees, without reading what surrounds them.</summary>
internal sealed class PathFilter
{
    private readonly IObjectStore _store;
    private readonly GitPath[][] _paths;

    public PathFilter(IObjectStore store, IEnumerable<GitPath> paths)
    {
        _store = store;
        _paths = [.. paths.Select(PathParts.Split)];
    }

    /// <param name="left">A tree, or null for an empty one.</param>
    /// <param name="right">Another tree.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public bool AreSame(ObjectId? left, ObjectId right, CancellationToken cancellationToken) =>
        left == right || _paths.All(p => AreSame(left, right, p, cancellationToken));

    private bool AreSame(ObjectId? left, ObjectId? right, GitPath[] path, CancellationToken cancellationToken)
    {
        for (var i = 0; i < path.Length && left != right; i++)
        {
            var (x, y) = (Find(left, path[i], cancellationToken), Find(right, path[i], cancellationToken));
            if (i == path.Length - 1)
            {
                return x?.Id == y?.Id && x?.Mode == y?.Mode;
            }

            (left, right) = (GetTree(x), GetTree(y));
        }

        return true;
    }

    private GitTreeEntry? Find(ObjectId? tree, GitPath name, CancellationToken cancellationToken)
    {
        if (tree is not { } id)
        {
            return null;
        }

        var value = _store.Read(id, cancellationToken) ?? throw new GitObjectNotFoundException(id);
        foreach (var entry in TreeFormat.Read(value.Content, _store.Algorithm))
        {
            if (entry.Name == name)
            {
                return entry;
            }
        }

        return null;
    }

    private static ObjectId? GetTree(GitTreeEntry? entry) => entry is { Mode: GitFileMode.Directory } ? entry.Value.Id : null;
}
