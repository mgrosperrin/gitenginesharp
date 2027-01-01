using GitEngineSharp.Objects;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>The files to restore: those that have one of the given paths, or that are in one of the given directories.</summary>
internal sealed class RestoreSelection
{
    private readonly HashSet<GitPath> _paths = [];

    /// <summary>The given paths that have designated nothing yet.</summary>
    private readonly HashSet<GitPath> _unused = [];
    private readonly bool _isWhole;

    /// <param name="paths">
    /// The paths from the root of the repository. A final "/" excludes files, and "." designates everything.
    /// </param>
    /// <exception cref="ArgumentException">A path is invalid, or there is none.</exception>
    public RestoreSelection(IEnumerable<GitPath> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
        {
            if (path == ".")
            {
                _isWhole = true;
                continue;
            }

            PathParts.Split(path);
            _paths.Add(path);
            _unused.Add(path);
        }

        if (!_isWhole && _paths.Count == 0)
        {
            throw new ArgumentException("There is no path. \".\" designates everything.", nameof(paths));
        }
    }

    /// <summary>Whether an entry must be restored.</summary>
    public bool Contains(IndexEntry entry)
    {
        if (_isWhole && _paths.Count == 0)
        {
            return true;
        }

        // Several paths can designate the same entry: each of them is used.
        var isSelected = Use(entry.Path) | (entry.Mode == GitFileMode.Submodule && UseDirectory(entry.Path));
        for (var directory = entry.Path.GetDirectory(); !directory.IsEmpty; directory = directory.GetDirectory())
        {
            isSelected |= Use(directory) | UseDirectory(directory);
        }

        return isSelected || _isWhole;
    }

    /// <summary>Checks that each path has designated something.</summary>
    /// <exception cref="GitException">A path designates no known file.</exception>
    public void ThrowIfUnused()
    {
        foreach (var path in _unused)
        {
            throw new GitException($"'{UntrustedText.Neutralize(path.ToString())}' does not designate any file that Git knows.");
        }
    }

    private bool UseDirectory(GitPath path) => Use(new GitPath((byte[])[.. path.Bytes, (byte)'/']));

    private bool Use(GitPath path)
    {
        _unused.Remove(path);
        return _paths.Contains(path);
    }
}
