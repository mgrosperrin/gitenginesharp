using System.IO.Enumeration;
using GitEngineSharp.Ignoring;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>Finds the files of a working tree that are not in the index, without following symbolic links.</summary>
/// <remarks>
/// A directory that contains another repository is a single entry, whatever the mode. Empty directories, pipes, sockets and devices are left
/// out, as in Git. Unlike Git, which only prints a warning, this class throws if a directory cannot be read.
/// </remarks>
internal sealed class WorkingTreeWalker
{
    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private readonly DiskRepository _repository;
    private readonly TrackedPaths _tracked;
    private readonly bool _ignoreCase;
    private readonly bool _isComposed;
    private readonly GitUntrackedFilesMode _untrackedMode;
    private readonly GitIgnoredFilesMode _ignoredMode;
    private readonly List<GitPath> _untracked = [];
    private readonly List<GitPath> _ignored = [];

    private WorkingTreeWalker(DiskRepository repository, StagingIndex index, GitUntrackedFilesMode untracked, GitIgnoredFilesMode ignored)
    {
        _repository = repository;
        _ignoreCase = repository.Configuration.GetBoolean("core.ignoreCase") ?? false;
        _isComposed = OperatingSystem.IsMacOS() && (repository.Configuration.GetBoolean("core.precomposeUnicode") ?? false);
        _tracked = new TrackedPaths(index, _ignoreCase);
        (_untrackedMode, _ignoredMode) = (untracked, ignored);
    }

    /// <summary>What a directory contains. A greater value hides the others.</summary>
    private enum Content
    {
        Nothing,
        Ignored,
        Untracked,
    }

    /// <summary>Lists the files.</summary>
    /// <param name="repository">The repository, which must have a working tree.</param>
    /// <param name="index">The tracked files.</param>
    /// <param name="untracked">Whether to list all the files, or only the names of the directories without any tracked file.</param>
    /// <param name="ignored">Which ignored files to list.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="GitInvalidDataException">A ".gitignore" file is too large, or the configuration is invalid.</exception>
    /// <exception cref="IOException">A directory cannot be read, or a name is not valid Unicode.</exception>
    /// <exception cref="UnauthorizedAccessException">A directory cannot be read.</exception>
    public static UntrackedFiles Walk(
        DiskRepository repository,
        StagingIndex index,
        GitUntrackedFilesMode untracked,
        GitIgnoredFilesMode ignored,
        CancellationToken cancellationToken) =>
        untracked == GitUntrackedFilesMode.None
            ? new UntrackedFiles([], [])
            : new WorkingTreeWalker(repository, index, untracked, ignored).Walk(default, IgnoreDirectory.Open(repository), cancellationToken);

    /// <summary>Lists all the files of a directory.</summary>
    /// <param name="repository">The repository, which must have a working tree.</param>
    /// <param name="index">The tracked files.</param>
    /// <param name="path">The path of the directory, or an empty one for the whole working tree. It must not be behind a link.</param>
    /// <param name="rules">What is ignored in the directory.</param>
    /// <param name="includesIgnored">Whether to list the ignored files too.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <inheritdoc cref="Walk(DiskRepository, StagingIndex, GitUntrackedFilesMode, GitIgnoredFilesMode, CancellationToken)"/>
    public static UntrackedFiles WalkDirectory(
        DiskRepository repository, StagingIndex index, GitPath path, IgnoreDirectory rules, bool includesIgnored, CancellationToken cancellationToken)
    {
        var ignored = includesIgnored ? GitIgnoredFilesMode.Traditional : GitIgnoredFilesMode.None;
        return new WorkingTreeWalker(repository, index, GitUntrackedFilesMode.All, ignored).Walk(path, rules, cancellationToken);
    }

    private UntrackedFiles Walk(GitPath start, IgnoreDirectory rules, CancellationToken cancellationToken)
    {
        var filePath = Path.Join(_repository.WorkTree, start.ToString());
        byte[] prefix = start.IsEmpty ? [] : [.. start.Bytes, (byte)'/'];
        var directories = new Stack<Directory>();
        directories.Push(new Directory(rules, filePath, prefix, isCollapsed: false, 0, 0) { Entries = ReadEntries(filePath) });
        while (directories.TryPeek(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (directory.Position < directory.Entries.Count)
            {
                var (name, isDirectory) = directory.Entries[directory.Position++];
                if (IsGitDirectory(name))
                {
                    continue;
                }

                if (!isDirectory)
                {
                    AddFile(directory, name);
                }
                else if (EnterDirectory(directory, name) is { } child)
                {
                    directories.Push(child);
                }

                continue;
            }

            directories.Pop();
            if (directory.IsCollapsed)
            {
                Collapse(directory, directories.Peek());
            }
        }

        _untracked.Sort();
        _ignored.Sort();
        return new UntrackedFiles(_untracked, _ignored);
    }

    private static bool IsIgnored(Directory parent, GitPath name, bool isDirectory) =>
        parent.Rules.Find(name, isDirectory) is { IsNegated: false };

    private bool IsGitDirectory(GitPath name) =>
        name.Bytes.SequenceEqual(".git"u8) || (_ignoreCase && System.Text.Ascii.EqualsIgnoreCase(name.Bytes, ".git"u8));

    private List<(GitPath Name, bool IsDirectory)> ReadEntries(string path)
    {
        var entries = new List<(GitPath Name, bool IsDirectory)>();
        HashSet<string>? suspects = null;
        try
        {
            foreach (var (name, isDirectory) in new FileSystemEnumerable<(string, bool)>(path, Read, AllEntries))
            {
                // Several names that .NET cannot decode, and a valid one, can look the same.
                if (name.Contains('\uFFFD', StringComparison.Ordinal) && !(suspects ??= []).Add(name))
                {
                    throw new IOException($"The directory '{UntrustedText.Neutralize(path)}' contains names that are not valid Unicode.");
                }

                entries.Add((FileNames.FromFileSystem(path, name, _isComposed), isDirectory));
            }
        }
        catch (DirectoryNotFoundException)
        {
            // It has just been deleted.
        }

        return entries;

        // A link to a directory is not a directory.
        static (string Name, bool IsDirectory) Read(ref FileSystemEntry entry) => (
            entry.FileName.ToString(),
            entry.IsDirectory
                && !(entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && new DirectoryInfo(entry.ToFullPath()).LinkTarget is not null));
    }

    private void AddFile(Directory parent, GitPath name)
    {
        var path = parent.GetPath(name);
        if (_tracked.Find(path) is not null)
        {
            return;
        }

        var isIgnored = IsIgnored(parent, name, isDirectory: false);
        if ((isIgnored && _ignoredMode == GitIgnoredFilesMode.None) || !SpecialFile.IsSpecial(parent.GetFilePath(name)))
        {
            Add(parent, path, isIgnored);
        }
    }

    private void Add(Directory parent, GitPath path, bool isIgnored)
    {
        if (!isIgnored)
        {
            _untracked.Add(path);
        }
        else if (_ignoredMode != GitIgnoredFilesMode.None)
        {
            _ignored.Add(path);
        }

        Mark(parent, isIgnored ? Content.Ignored : Content.Untracked);
    }

    private void Mark(Directory directory, Content content)
    {
        directory.Content = (Content)Math.Max((int)directory.Content, (int)content);
        if (directory.IsCollapsed && directory.Content == Content.Untracked && _ignoredMode == GitIgnoredFilesMode.None)
        {
            // The rest would change nothing.
            directory.Position = directory.Entries.Count;
        }
    }

    /// <summary>Returns the directory if its content must be examined.</summary>
    private Directory? EnterDirectory(Directory parent, GitPath name)
    {
        var path = parent.GetPath(name);
        var isIgnored = IsIgnored(parent, name, isDirectory: true);
        if (isIgnored && _ignoredMode == GitIgnoredFilesMode.None)
        {
            Mark(parent, Content.Ignored);
            return null;
        }

        var filePath = parent.GetFilePath(name);
        var isTracked = _tracked.ContainsDirectory(path);
        if (!isTracked)
        {
            if (_tracked.Find(path) is { Mode: GitFileMode.Submodule })
            {
                return null;
            }

            if ((isIgnored && _ignoredMode == GitIgnoredFilesMode.Matching) || NestedRepository.Find(filePath, _repository) is not null)
            {
                Add(parent, new GitPath((byte[])[.. path.Bytes, (byte)'/']), isIgnored);
                return null;
            }
        }

        var isCollapsed = !isTracked && _untrackedMode == GitUntrackedFilesMode.Normal;
        return new Directory(
            parent.Rules.Enter(name), filePath, [.. path.Bytes, (byte)'/'], isCollapsed, _untracked.Count, _ignored.Count)
        {
            Entries = ReadEntries(filePath),
        };
    }

    /// <summary>Replaces what was found in a directory by the directory itself.</summary>
    private void Collapse(Directory directory, Directory parent)
    {
        var path = new GitPath(directory.Prefix);
        switch (directory.Content)
        {
            case Content.Untracked:
                _untracked.RemoveRange(directory.UntrackedCount, _untracked.Count - directory.UntrackedCount);
                Add(parent, path, isIgnored: false);
                break;
            case Content.Ignored when _ignoredMode != GitIgnoredFilesMode.Matching:
                _ignored.RemoveRange(directory.IgnoredCount, _ignored.Count - directory.IgnoredCount);
                Add(parent, path, isIgnored: true);
                break;
            default:
                // Empty, or no rule designates the directory itself.
                break;
        }
    }

    /// <summary>A directory whose entries are being examined.</summary>
    /// <param name="rules">What is ignored.</param>
    /// <param name="filePath">The full path.</param>
    /// <param name="prefix">The path from the root of the working tree, with a final "/" except for the root.</param>
    /// <param name="isCollapsed">Whether to list only the name of the directory.</param>
    /// <param name="untrackedCount">The number of untracked files found before the directory.</param>
    /// <param name="ignoredCount">The number of ignored files found before the directory.</param>
    private sealed class Directory(
        IgnoreDirectory rules, string filePath, byte[] prefix, bool isCollapsed, int untrackedCount, int ignoredCount)
    {
        public IgnoreDirectory Rules => rules;

        public byte[] Prefix => prefix;

        public bool IsCollapsed => isCollapsed;

        public int UntrackedCount => untrackedCount;

        public int IgnoredCount => ignoredCount;

        public required List<(GitPath Name, bool IsDirectory)> Entries { get; init; }

        /// <summary>The next entry to examine.</summary>
        public int Position { get; set; }

        public Content Content { get; set; }

        public GitPath GetPath(GitPath name) => new((byte[])[.. prefix, .. name.Bytes]);

        public string GetFilePath(GitPath name) => Path.Join(filePath, name.ToString());
    }
}
