using System.Collections.Concurrent;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Reads the state of files from their Git paths. What is behind a symbolic link is not in the working tree. Several threads can use it, for
/// a single operation: the directories are examined once.
/// </summary>
internal sealed class WorkingTreeFiles(string root)
{
    private readonly ConcurrentDictionary<GitPath, bool> _directories = [];

    /// <summary>Reads the state of a file.</summary>
    /// <returns>The state, or null if there is nothing or if a parent is not a real directory.</returns>
    /// <exception cref="IOException">The path is not valid UTF-8, or its state cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The state cannot be read.</exception>
    public FileState? Read(GitPath path)
    {
        var parent = path.Memory[..Math.Max(0, path.Bytes.LastIndexOf((byte)'/'))];
        return IsDirectory(parent) ? ReadState(path) : null;
    }

    /// <summary>The path of a file for the file system. The file must exist.</summary>
    public string GetFullPath(GitPath path) => Path.Join(root, FileNames.ToFileSystem(path));

    private FileState? ReadState(GitPath path) => FileNames.ToFileSystem(path) is { } name ? FileState.Read(Path.Join(root, name)) : null;

    private bool IsDirectory(ReadOnlyMemory<byte> path)
    {
        if (path.IsEmpty)
        {
            return true;
        }

        if (_directories.TryGetValue(new GitPath(path), out var isDirectory))
        {
            return isDirectory;
        }

        // From the root, and no further than the first one that is missing: a hostile index can contain very long paths.
        var length = 0;
        do
        {
            var separator = path.Span[(length + 1)..].IndexOf((byte)'/');
            length = separator < 0 ? path.Length : length + 1 + separator;
            isDirectory = _directories.GetOrAdd(new GitPath(path[..length]), p => ReadState(p)?.Mode == GitFileMode.Directory);
        }
        while (isDirectory && length < path.Length);
        return _directories.GetOrAdd(new GitPath(path), isDirectory);
    }
}
