using GitEngineSharp.Objects;

namespace GitEngineSharp.Diff;

/// <summary>The files to compare in a directory: all of them, or those of some paths.</summary>
internal sealed class PathSelection
{
    private readonly Dictionary<GitPath, PathSelection> _children = [];
    private bool _isWhole;

    /// <summary>Whether the path was given with a final "/", which excludes files.</summary>
    private bool _isDirectory;

    /// <summary>Everything.</summary>
    public static PathSelection All { get; } = new() { _isWhole = true };

    /// <summary>Selects paths given from the root of the repository, or everything if there is none.</summary>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    public static PathSelection Create(IReadOnlyCollection<GitPath> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return All;
        }

        var root = new PathSelection();
        foreach (var path in paths)
        {
            var node = root;
            foreach (var part in PathParts.Split(path))
            {
                if (!node._children.TryGetValue(part, out var child))
                {
                    node._children.Add(part, child = new PathSelection());
                }

                node = child;
            }

            var isDirectory = path.Bytes[^1] == '/';
            node._isDirectory = isDirectory && (!node._isWhole || node._isDirectory);
            node._isWhole = true;
        }

        return root;
    }

    /// <summary>What to compare in an entry of the directory, or null if there is nothing.</summary>
    public PathSelection? Find(GitTreeEntry entry)
    {
        if (_isWhole)
        {
            return All;
        }

        if (!_children.TryGetValue(entry.Name, out var child))
        {
            return null;
        }

        // As in Git, a submodule is also a directory.
        var isSelected = entry.Mode switch
        {
            GitFileMode.Directory => true,
            GitFileMode.Submodule => child._isWhole,
            _ => child._isWhole && !child._isDirectory,
        };
        return isSelected ? child : null;
    }
}
