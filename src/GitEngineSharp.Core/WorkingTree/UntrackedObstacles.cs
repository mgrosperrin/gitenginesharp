using GitEngineSharp.Ignoring;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Finds the untracked files that a checkout would lose because they are at the place of files to write. Like Git, a checkout can lose
/// those that are ignored. Unlike Git, never a repository, even if it is ignored or if it is that of a submodule.
/// </summary>
/// <param name="repository">The repository, which must have a working tree.</param>
/// <param name="files">The files of the working tree.</param>
/// <param name="isTracked">Tells whether a path is in the index. The caller decides for these ones.</param>
internal sealed class UntrackedObstacles(DiskRepository repository, WorkingTreeFiles files, Predicate<GitPath> isTracked)
{
    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private readonly bool _isComposed = OperatingSystem.IsMacOS() && (repository.Configuration.GetBoolean("core.precomposeUnicode") ?? false);
    private readonly Dictionary<GitPath, IgnoreDirectory> _rules = [];
    private readonly HashSet<GitPath> _parents = [];

    /// <summary>The files that would be lost.</summary>
    public SortedSet<GitPath> Blocking { get; } = [];

    /// <summary>What can be deleted, and whether it is a directory.</summary>
    public Dictionary<GitPath, bool> Replaceable { get; } = [];

    /// <summary>Examines the place of a file, or of the directory of a submodule.</summary>
    /// <param name="path">The path.</param>
    /// <param name="isSubmodule">Whether an existing directory is suitable, whatever it contains.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="IOException">A file or a directory cannot be read, or has a name that is not valid Unicode.</exception>
    /// <exception cref="UnauthorizedAccessException">A file or a directory cannot be read.</exception>
    public void Check(GitPath path, bool isSubmodule, CancellationToken cancellationToken)
    {
        if (!CheckParents(path.GetDirectory()) || files.Read(path) is not { } state)
        {
            return;
        }

        if (state.Mode != GitFileMode.Directory)
        {
            if (isTracked(path) || IsIgnored(path, isDirectory: false))
            {
                Replaceable.TryAdd(path, false);
            }
            else
            {
                Blocking.Add(path);
            }
        }
        else if (!isSubmodule && CheckDirectory(path, cancellationToken))
        {
            Replaceable.TryAdd(path, true);
        }
    }

    /// <summary>Examines the parents of a file, from the root.</summary>
    /// <returns>Whether they are all directories. Otherwise, there is nothing at the path.</returns>
    private bool CheckParents(GitPath directory)
    {
        if (directory.IsEmpty || _parents.Contains(directory))
        {
            return true;
        }

        for (var length = 0; length < directory.Bytes.Length;)
        {
            var separator = directory.Bytes[(length + 1)..].IndexOf((byte)'/');
            length = separator < 0 ? directory.Bytes.Length : length + 1 + separator;
            var parent = new GitPath(directory.Memory[..length]);
            if (_parents.Contains(parent))
            {
                continue;
            }

            if (files.Read(parent) is not { } state)
            {
                return false;
            }

            if (state.Mode != GitFileMode.Directory)
            {
                if (isTracked(parent) || IsIgnored(parent, isDirectory: false))
                {
                    Replaceable.TryAdd(parent, false);
                }
                else
                {
                    Blocking.Add(parent);
                }

                return false;
            }

            _parents.Add(parent);
        }

        return true;
    }

    /// <summary>Whether nothing prevents a directory from being deleted.</summary>
    private bool CheckDirectory(GitPath path, CancellationToken cancellationToken)
    {
        var count = Blocking.Count;
        var directories = new Stack<(GitPath Path, IgnoreDirectory Rules)>();
        directories.Push((path, GetRules(path)));
        while (directories.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullPath = files.GetFullPath(directory.Path);
            if (NestedRepository.HasGitEntry(fullPath))
            {
                Blocking.Add(new GitPath((byte[])[.. directory.Path.Bytes, (byte)'/']));
                continue;
            }

            foreach (var item in new DirectoryInfo(fullPath).EnumerateFileSystemInfos("*", AllEntries))
            {
                var name = FileNames.FromFileSystem(fullPath, item.Name, _isComposed);
                var child = new GitPath((byte[])[.. directory.Path.Bytes, (byte)'/', .. name.Bytes]);
                if (FileState.Read(item.FullName)?.Mode == GitFileMode.Directory)
                {
                    directories.Push((child, directory.Rules.Enter(name)));
                }
                else if (!isTracked(child) && directory.Rules.Find(name, isDirectory: false) is not { IsNegated: false })
                {
                    Blocking.Add(child);
                }
            }
        }

        return Blocking.Count == count;
    }

    private bool IsIgnored(GitPath path, bool isDirectory) =>
        GetRules(path.GetDirectory()).Find(path.GetName(), isDirectory) is { IsNegated: false };

    /// <summary>Gives what is ignored in a directory, which must exist.</summary>
    private IgnoreDirectory GetRules(GitPath directory)
    {
        if (!_rules.TryGetValue(default, out var rules))
        {
            _rules.Add(default, rules = IgnoreDirectory.Open(repository));
        }

        for (var length = 0; length < directory.Bytes.Length;)
        {
            var start = length == 0 ? 0 : length + 1;
            var separator = directory.Bytes[start..].IndexOf((byte)'/');
            length = separator < 0 ? directory.Bytes.Length : start + separator;
            var path = new GitPath(directory.Memory[..length]);
            if (!_rules.TryGetValue(path, out var child))
            {
                _rules.Add(path, child = rules.Enter(new GitPath(directory.Memory[start..length])));
            }

            rules = child;
        }

        return rules;
    }
}
