using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Gives the spelling with which a path must be stored if the file system accepts several ones: "core.ignoreCase" and "core.precomposeUnicode".
/// Like Git, prefers that of the index.
/// </summary>
internal sealed class PathSpelling
{
    private readonly StagingIndex _index;
    private readonly WorkingTreeFiles _files;
    private readonly bool _isComposed;

    /// <summary>The files of the index and their directories, in lower case, or null if the case matters.</summary>
    private readonly Dictionary<GitPath, GitPath>? _tracked;
    private readonly Dictionary<GitPath, Dictionary<GitPath, GitPath>> _directories = [];

    public PathSpelling(DiskRepository repository, StagingIndex index, WorkingTreeFiles files)
    {
        (_index, _files) = (index, files);
        _isComposed = OperatingSystem.IsMacOS() && (repository.Configuration.GetBoolean("core.precomposeUnicode") ?? false);
        if (repository.Configuration.GetBoolean("core.ignoreCase") != true)
        {
            return;
        }

        _tracked = [];
        foreach (var entry in index.Entries)
        {
            // A directory is known as soon as its parents are.
            for (var path = entry.Path; !path.IsEmpty && _tracked.TryAdd(TrackedPaths.FoldCase(path), path);)
            {
                path = path.GetDirectory();
            }
        }
    }

    /// <summary>Gives the path of a file as the index must store it: with the names of the directories that it already has.</summary>
    /// <param name="path">The path on the disk.</param>
    public GitPath GetStored(GitPath path)
    {
        if (_tracked is null)
        {
            return path;
        }

        for (var start = path; !start.IsEmpty; start = start.GetDirectory())
        {
            // The index can contain several spellings.
            if (WorkingTreePaths.FindEntry(_index, start) is not null || !_index.GetEntries(start).IsEmpty)
            {
                return path;
            }

            if (_tracked.TryGetValue(TrackedPaths.FoldCase(start), out var known))
            {
                return new GitPath((byte[])[.. known.Bytes, .. path.Bytes[start.Bytes.Length..]]);
            }
        }

        return path;
    }

    /// <summary>Gives the path of a file as the disk stores it. If it does not exist, the path does not change.</summary>
    /// <param name="path">A path that the application gives.</param>
    /// <exception cref="IOException">A directory cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">A directory cannot be read.</exception>
    public GitPath GetActual(GitPath path)
    {
        path = _isComposed ? new GitPath(path.ToString().Normalize()) : path;
        if (_tracked is null || _files.Read(path) is null)
        {
            return path;
        }

        GitPath result = default;
        foreach (var name in Objects.PathParts.Split(path))
        {
            if (!_directories.TryGetValue(result, out var names))
            {
                _directories.Add(result, names = ReadNames(result));
            }

            var actual = names.ContainsKey(name) ? name : names.GetValueOrDefault(TrackedPaths.FoldCase(name), name);
            result = new GitPath(result.IsEmpty ? actual.Memory : (byte[])[.. result.Bytes, (byte)'/', .. actual.Bytes]);
        }

        return result;
    }

    /// <summary>Gives the names of a directory, each of them under its own spelling and in lower case.</summary>
    private Dictionary<GitPath, GitPath> ReadNames(GitPath directory)
    {
        var path = _files.GetFullPath(directory);
        var names = new Dictionary<GitPath, GitPath>();
        foreach (var file in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            var name = FileNames.FromFileSystem(path, file.Name, _isComposed);
            names[name] = name;
            names.TryAdd(TrackedPaths.FoldCase(name), name);
        }

        return names;
    }
}
