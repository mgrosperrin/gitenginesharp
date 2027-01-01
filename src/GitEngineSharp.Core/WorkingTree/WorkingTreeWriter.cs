using GitEngineSharp.Files;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Changes the files of a working tree. Nothing is ever written or deleted through a symbolic link: each parent directory is examined, files
/// are only created where there is nothing, and links are created last, so that a hostile commit cannot use its own ones.
/// </summary>
/// <param name="root">The working tree.</param>
internal sealed class WorkingTreeWriter(string root)
{
    private const UnixFileMode FileAccessMode = (UnixFileMode)0x1B6; // 0666, which the system restricts.
    private const UnixFileMode ExecutableAccessMode = (UnixFileMode)0x1FF; // 0777

    /// <summary>The directories that are known to be real ones.</summary>
    private readonly HashSet<GitPath> _directories = [];

    private readonly HashSet<GitPath> _created = [];
    private readonly List<string> _warnings = [];
    private readonly List<IndexEntry> _written = [];

    /// <summary>What Git also reports without failing.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Applies a plan, and records the properties of the new files in its index.</summary>
    /// <param name="plan">The plan, computed just before.</param>
    /// <param name="cancellationToken">Cancels the operation, even if some files are already changed.</param>
    /// <exception cref="GitException">An object is corrupted.</exception>
    /// <exception cref="IOException">
    /// A file cannot be changed, or something has just been written at its place. The previous ones are already changed.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be changed, with the same consequences.</exception>
    public void Apply(CheckoutPlan plan, CancellationToken cancellationToken)
    {
        Remove(plan.Removed, cancellationToken);
        var contents = plan.Contents!;
        foreach (var entry in plan.Written.Where(e => !contents.IsLink(e)).Concat(plan.Written.Where(contents.IsLink)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(entry, plan, contents, cancellationToken);
            if (plan.Index.Find(entry.Path) is { } known && known.Mode == entry.Mode && known.Id == entry.Id && entry.Mode != GitFileMode.Submodule)
            {
                plan.Index.SetStamp(entry.Path, ReadState(entry.Path)?.Stamp ?? default);
            }
        }
    }

    /// <summary>Deletes the files that were written, with the directories that become empty.</summary>
    public void Undo()
    {
        Remove(_written, CancellationToken.None);
        RemoveEmptyParents(_created);
    }

    /// <summary>Deletes a file, or a link itself.</summary>
    private static void DeleteFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                // A link to a directory.
                FileRetry.Run(() => Directory.Delete(path));
                return;
            }

            if (attributes.HasFlag(FileAttributes.ReadOnly) && !attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                File.SetAttributes(path, FileAttributes.Normal);
            }
        }

        FileRetry.Run(() => File.Delete(path));
    }

    /// <summary>Deletes a directory with all that it contains. The targets of links stay.</summary>
    private static void DeleteDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options).Where(f => f.IsReadOnly))
            {
                file.IsReadOnly = false;
            }
        }

        FileRetry.Run(() => Directory.Delete(path, recursive: true));
    }

    private static string Show(GitPath path) => UntrustedText.Neutralize(path.ToString());

    private void Remove(List<IndexEntry> entries, CancellationToken cancellationToken)
    {
        var parents = new HashSet<GitPath>();
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parent = entry.Path.GetDirectory();
            if (!IsDirectory(parent))
            {
                continue;
            }

            parents.Add(parent);
            if (ReadState(entry.Path) is not { } state)
            {
                continue;
            }

            var path = GetFullPath(entry.Path)!;
            if (entry.Mode == GitFileMode.Submodule)
            {
                if (state.Mode != GitFileMode.Directory || Directory.EnumerateFileSystemEntries(path).Any())
                {
                    _warnings.Add($"The directory of the submodule '{Show(entry.Path)}' is not deleted, because it is not empty.");
                    continue;
                }

                DeleteEmptyDirectory(entry.Path);
            }
            else if (state.Mode != GitFileMode.Directory)
            {
                DeleteFile(path);
            }
        }

        RemoveEmptyParents(parents);
    }

    private void RemoveEmptyParents(HashSet<GitPath> directories)
    {
        // The deepest ones first, since their parents can then become empty.
        var remaining = new PriorityQueue<GitPath, int>(directories.Select(d => (d, -d.Bytes.Length)));
        while (remaining.TryDequeue(out var directory, out _))
        {
            if (directory.IsEmpty || !Directory.Exists(GetFullPath(directory)) || Directory.EnumerateFileSystemEntries(GetFullPath(directory)!).Any())
            {
                continue;
            }

            DeleteEmptyDirectory(directory);
            var parent = directory.GetDirectory();
            if (directories.Add(parent))
            {
                remaining.Enqueue(parent, -parent.Bytes.Length);
            }
        }
    }

    private void DeleteEmptyDirectory(GitPath path)
    {
        _directories.Remove(path);
        try
        {
            Directory.Delete(GetFullPath(path)!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another program uses it or has just written something there. Git leaves it too.
        }
    }

    private void Write(IndexEntry entry, CheckoutPlan plan, CheckoutContents contents, CancellationToken cancellationToken)
    {
        CreateParents(entry.Path, plan);
        var path = GetFullPath(entry.Path) ?? throw new IOException($"The name of the file '{Show(entry.Path)}' is not possible on this system.");
        if (ReadState(entry.Path) is { } state)
        {
            if (entry.Mode == GitFileMode.Submodule && state.Mode == GitFileMode.Directory)
            {
                return;
            }

            Clear(entry.Path, state, plan);
        }

        if (entry.Mode == GitFileMode.Submodule)
        {
            // Like Git without "--recurse-submodules".
            Directory.CreateDirectory(path);
        }
        else if (contents.IsLink(entry))
        {
            var target = contents.ReadTarget(entry, cancellationToken);

            // Only Windows distinguishes the two kinds of links.
            if (OperatingSystem.IsWindows() && IsLinkToDirectory(entry.Path, target))
            {
                Directory.CreateSymbolicLink(path, target);
            }
            else
            {
                File.CreateSymbolicLink(path, target);
            }
        }
        else
        {
            CreateFile(path, entry.Mode, contents.Read(entry, _warnings.Add, cancellationToken));
        }

        _written.Add(entry);
    }

    private static void CreateFile(string path, GitFileMode mode, ReadOnlyMemory<byte> content)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, BufferSize = 0 };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = mode == GitFileMode.Executable ? ExecutableAccessMode : FileAccessMode;
        }

        using var file = new FileStream(path, options);
        try
        {
            file.Write(content.Span);
        }
        catch
        {
            // A file cut in the middle would look like a change of the user.
            file.Dispose();
            File.Delete(path);
            throw;
        }
    }

    /// <summary>
    /// Whether the target of a link is a directory of the working tree. Nothing else is looked at, nor what is behind another link: the target
    /// comes from the repository, and Windows would send the identity of the user to the server of a path such as "//server/share".
    /// </summary>
    /// <param name="link">The path of the link.</param>
    /// <param name="target">Its target.</param>
    internal bool IsLinkToDirectory(GitPath link, string target)
    {
        target = target.Replace('\\', '/');
        if (target.StartsWith('/') || target.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        var current = link.GetDirectory();
        foreach (var name in target.Split('/'))
        {
            switch (name)
            {
                case "" or ".":
                    break;
                case ".." when current.IsEmpty:
                    return false;
                case "..":
                    current = current.GetDirectory();
                    break;
                default:
                    current = current.IsEmpty ? name : $"{current}/{name}";
                    if (ReadState(current)?.Mode != GitFileMode.Directory)
                    {
                        return false;
                    }

                    break;
            }
        }

        return true;
    }

    /// <summary>Creates the directories that are missing. What takes their place is deleted, if this is allowed.</summary>
    private void CreateParents(GitPath path, CheckoutPlan plan)
    {
        var parent = path.GetDirectory();
        if (IsKnown(parent))
        {
            return;
        }

        for (var length = 0; length < parent.Bytes.Length;)
        {
            var separator = parent.Bytes[(length + 1)..].IndexOf((byte)'/');
            length = separator < 0 ? parent.Bytes.Length : length + 1 + separator;
            var directory = new GitPath(parent.Memory[..length]);
            if (IsKnown(directory))
            {
                continue;
            }

            var state = ReadState(directory);
            if (state?.Mode != GitFileMode.Directory)
            {
                if (state is { } other)
                {
                    Clear(directory, other, plan);
                }

                Directory.CreateDirectory(GetFullPath(directory) ?? throw new IOException($"The name of the directory '{Show(directory)}' is not possible on this system."));

                _created.Add(directory);

                // Another program could have created a link there: creating a directory would not fail.
                if (ReadState(directory)?.Mode != GitFileMode.Directory)
                {
                    throw new IOException($"'{Show(directory)}' has just been replaced by something else than a directory.");
                }
            }

            _directories.Add(directory);
        }
    }

    /// <summary>Deletes what is at the place of a file or a directory to create.</summary>
    private void Clear(GitPath path, FileState state, CheckoutPlan plan)
    {
        var isDirectory = state.Mode == GitFileMode.Directory;
        if (plan.Replaceable is { } replaceable && !(replaceable.TryGetValue(path, out var isExpectedDirectory) && isDirectory == isExpectedDirectory))
        {
            throw new IOException($"Something has just been written in '{Show(path)}': it was not replaced.");
        }

        if (isDirectory)
        {
            DeleteDirectory(GetFullPath(path)!);
            _directories.Clear();
        }
        else
        {
            DeleteFile(GetFullPath(path)!);
        }
    }

    /// <summary>Whether a directory exists, without any link in its path.</summary>
    private bool IsDirectory(GitPath path)
    {
        for (var length = 0; !IsKnown(path) && length < path.Bytes.Length;)
        {
            var separator = path.Bytes[(length + 1)..].IndexOf((byte)'/');
            length = separator < 0 ? path.Bytes.Length : length + 1 + separator;
            var directory = new GitPath(path.Memory[..length]);
            if (!IsKnown(directory))
            {
                if (ReadState(directory)?.Mode != GitFileMode.Directory)
                {
                    return false;
                }

                _directories.Add(directory);
            }
        }

        return true;
    }

    private bool IsKnown(GitPath directory) => directory.IsEmpty || _directories.Contains(directory);

    private FileState? ReadState(GitPath path) => GetFullPath(path) is { } fullPath ? FileState.Read(fullPath) : null;

    private string? GetFullPath(GitPath path) => FileNames.ToFileSystem(path) is { } name ? Path.Join(root, name) : null;
}
