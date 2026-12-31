using System.Buffers;
using GitEngineSharp.Features;
using GitEngineSharp.Hashing;
using GitEngineSharp.Objects;

namespace GitEngineSharp;

/// <summary>
/// Builds a complete tree in memory, without a disk, from nothing or from the tree of a commit. Files can be added concurrently.
/// </summary>
/// <remarks>
/// Paths use "/" and are relative to the root. Those that could harm a checkout are refused: "..", ".git" and their
/// Windows and macOS variants. Contents are not copied: they must not change until the tree has been sent or stored.
/// </remarks>
public sealed class GitTreeBuilder
{
    // Default value of "core.maxTreeDepth": beyond it, Git refuses to read the tree.
    private const int MaxDepth = 2048;
    private const int BufferSize = 64 * 1024;

    private readonly GitHashAlgorithm _algorithm;
    private readonly Lock _lock = new();
    private readonly DirectoryNode _root = new();

    // The repository and the tree of the commit from which the builder was created, if any.
    private readonly GitRepository? _repository;
    private readonly ObjectId? _originalId;

    // What is known to be in the tree of this commit: it will not be sent again.
    private readonly HashSet<ObjectId> _knownIds = [];

    /// <summary>Creates an empty tree.</summary>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    public GitTreeBuilder(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        _ = ObjectId.GetByteLength(algorithm);
        _algorithm = algorithm;
    }

    private GitTreeBuilder(GitRepository repository, ObjectId treeId)
        : this(repository.HashAlgorithm)
    {
        _repository = repository;
        _originalId = treeId;
        _knownIds.Add(treeId);
        _root = OpenDirectory(treeId);
    }

    /// <summary>Starts from the tree of a commit, in order to change some files. The others are neither read nor sent again.</summary>
    /// <param name="repository">The repository that has the commit. It must not be disposed before the last build.</param>
    /// <param name="commitId">
    /// The commit. It must be a parent of the one that will be made with the tree: this is how the server is known to have its files.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A builder that contains all the files of the commit.</returns>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitException">
    /// The object is not a commit, or its root directory contains a dangerous name. The same applies to other directories when they are
    /// changed.
    /// </exception>
    public static GitTreeBuilder FromCommit(GitRepository repository, ObjectId commitId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return new GitTreeBuilder(repository, repository.ReadCommit(commitId, cancellationToken).TreeId);
    }

    /// <summary>Adds a file whose content is in memory.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="content">The content. For a symbolic link, the path of its target.</param>
    /// <param name="mode">A file, an executable file or a symbolic link.</param>
    /// <returns>The ID of the content.</returns>
    /// <exception cref="ArgumentException">The path is refused, or conflicts with another one.</exception>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public ObjectId AddFile(GitPath path, ReadOnlyMemory<byte> content, GitFileMode mode = GitFileMode.File)
    {
        ValidateFileMode(mode);
        CheckPath(path, mode);
        var blob = GitBlob.Create(content, _algorithm);
        AddNode(path, mode, blob.Id, ObjectSource.FromObject(blob));
        return blob.Id;
    }

    /// <summary>Adds a file, or replaces the one that has this path.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="content">The content. For a symbolic link, the path of its target.</param>
    /// <param name="mode">
    /// A file, an executable file or a symbolic link. If null, an executable file stays so, and anything else becomes a file.
    /// </param>
    /// <returns>The ID of the content.</returns>
    /// <exception cref="ArgumentException">The path is refused, or is that of a directory or a submodule.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The file is stored with Git LFS. Its content would no longer be. If this is what you want, remove the file, then add it.
    /// </exception>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public ObjectId SetFile(GitPath path, ReadOnlyMemory<byte> content, GitFileMode? mode = null)
    {
        if (mode is { } given)
        {
            ValidateFileMode(given);
        }

        var blob = GitBlob.Create(content, _algorithm);
        lock (_lock)
        {
            var existing = CheckPathCore(path, mode ?? GitFileMode.File, canReplace: true);
            if (existing is { } file && IsLfsPointer(file) && !LfsPointer.IsPointer(content.Span))
            {
                throw new GitFeatureNotSupportedException(
                    GitFeature.Lfs, $"the content of '{path}'", "To store the file in Git itself, remove it, then add it.");
            }

            var newMode = mode ?? (existing?.Mode == GitFileMode.Executable ? GitFileMode.Executable : GitFileMode.File);
            AddNodeCore(path, new Node(null, newMode, blob.Id, ObjectSource.FromObject(blob)));
        }

        return blob.Id;
    }

    /// <summary>Removes a file, or a directory with all that it contains.</summary>
    /// <param name="path">The path to remove.</param>
    /// <returns>Whether there was something to remove.</returns>
    /// <exception cref="ArgumentException">The path is refused.</exception>
    public bool Remove(GitPath path)
    {
        lock (_lock)
        {
            // The mode of what is removed does not matter: only names that no builder can contain are refused.
            CheckPathCore(path, GitFileMode.File, canReplace: true, isRemoval: true);
            var parents = new List<(DirectoryNode Directory, GitPath Name)>();
            var directory = _root;
            var names = Split(path.Memory).ToList();
            foreach (var name in names)
            {
                parents.Add((directory, name));
                if (!directory.Children.TryGetValue(name, out var child))
                {
                    return false;
                }

                if (parents.Count < names.Count)
                {
                    if (Open(directory, name, child) is not { } next)
                    {
                        return false;
                    }

                    directory = next;
                }
            }

            // Git has no empty directory, except the root.
            for (var i = parents.Count - 1; i >= 0; i--)
            {
                if (i == parents.Count - 1 || parents[i + 1].Directory.Children.Count == 0)
                {
                    parents[i].Directory.Children.Remove(parents[i].Name);
                }

                parents[i].Directory.IsChanged = true;
            }

            return true;
        }
    }

    /// <summary>
    /// Removes everything, in order to supply a complete set of files. Those that the original commit already has at the same place, or
    /// in the same directory, will not be sent again.
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
            _root.Children.Clear();
            _root.IsChanged = true;
        }
    }

    /// <summary>Adds a file whose content is read as a stream, without being held in memory.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="length">The exact size of the content, in bytes.</param>
    /// <param name="open">
    /// Opens the content from its beginning. Called once now, to compute the ID, then each time the content is sent or
    /// stored. The streams are disposed after use.
    /// </param>
    /// <param name="mode">A file, an executable file or a symbolic link.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The ID of the content.</returns>
    /// <exception cref="ArgumentException">The path is refused, or conflicts with another one.</exception>
    /// <exception cref="IOException">The content does not have the size that was given.</exception>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public async ValueTask<ObjectId> AddFileAsync(
        GitPath path,
        long length,
        Func<CancellationToken, ValueTask<Stream>> open,
        GitFileMode mode = GitFileMode.File,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentNullException.ThrowIfNull(open);
        ValidateFileMode(mode);
        CheckPath(path, mode);
        var id = await ComputeIdAsync(length, open, cancellationToken).ConfigureAwait(false);
        AddNode(path, mode, id, ObjectSource.FromStream(id, length, open));
        return id;
    }

    /// <summary>Adds an entry whose object already exists in the repository that will receive the tree.</summary>
    /// <param name="path">The path of the entry.</param>
    /// <param name="mode">What the entry is. For a submodule, the ID is that of its commit.</param>
    /// <param name="id">The ID of the existing object. Its presence is not checked.</param>
    /// <exception cref="ArgumentException">The path or the ID is refused, or the path conflicts with another one.</exception>
    public void AddExisting(GitPath path, GitFileMode mode, ObjectId id)
    {
        if (!Enum.IsDefined(mode) || mode == GitFileMode.None)
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (id.IsNull || id.Algorithm != _algorithm)
        {
            throw new ArgumentException("The ID is null or uses another hash algorithm.", nameof(id));
        }

        AddNode(path, mode, id, null);
    }

    /// <summary>Creates the trees. The builder can then be completed and used again.</summary>
    /// <returns>The root directory and the objects it needs.</returns>
    public GitTreeSnapshot Build()
    {
        lock (_lock)
        {
            return BuildCore();
        }
    }

    private GitTreeSnapshot BuildCore()
    {
        var objects = new Dictionary<ObjectId, ObjectSource>();
        GitTree? root = null;

        // From the deepest directories to the root, without recursion: the depth comes from the caller.
        var directories = new List<DirectoryNode> { _root };
        for (var i = 0; i < directories.Count; i++)
        {
            directories.AddRange(directories[i].Children.Values.Select(c => c.Directory).OfType<DirectoryNode>().Where(d => d.IsChanged));
        }

        var ids = new Dictionary<DirectoryNode, ObjectId>(directories.Count);
        for (var i = directories.Count - 1; i >= 0; i--)
        {
            // Unchanged directories are kept as they are, even if Git would write them in another way today.
            root = !directories[i].IsChanged && _originalId is { } original
                ? _repository!.ReadTree(original)
                : GitTree.Create(
                    directories[i].Children.Select(c => new GitTreeEntry(
                        c.Key, c.Value.Mode, c.Value.Directory is { IsChanged: true } child ? ids[child] : c.Value.Id)),
                    _algorithm);
            ids.Add(directories[i], root.Id);
            AddObject(root.Id, ObjectSource.FromObject(root));
            foreach (var child in directories[i].Children.Values)
            {
                AddObject(child.Id, child.Blob);
            }
        }

        return new GitTreeSnapshot(root!, objects.Values, isUnchanged: root!.Id == _originalId);

        void AddObject(ObjectId id, ObjectSource? source)
        {
            if (source is not null && !_knownIds.Contains(id))
            {
                objects.TryAdd(id, source);
            }
        }
    }

    /// <summary>Reads a directory of the original commit.</summary>
    /// <param name="id">The tree.</param>
    /// <param name="isEmpty">Whether to start from an empty directory, that only knows what the original one contains.</param>
    private DirectoryNode OpenDirectory(ObjectId id, bool isEmpty = false)
    {
        var directory = new DirectoryNode { IsChanged = isEmpty };
        foreach (var entry in _repository!.ReadTree(id).Entries)
        {
            if (!TreeNameRules.IsAllowed(entry.Name.Bytes, entry.Mode) || !directory.Original.TryAdd(entry.Name, entry))
            {
                throw new GitInvalidDataException(
                    $"The tree {id} cannot be changed: it contains '{UntrustedText.Neutralize(entry.Name.ToString())}', which is dangerous or duplicated.");
            }

            _knownIds.Add(entry.Id);
            if (!isEmpty)
            {
                directory.Children.Add(entry.Name, new Node(null, entry.Mode, entry.Id, null));
            }
        }

        return directory;
    }

    /// <summary>Gives a directory that contains another one, and reads it if necessary. Null if this is not a directory that is known.</summary>
    private DirectoryNode? Open(DirectoryNode parent, GitPath name, Node child)
    {
        if (child.Directory is null && child.Mode == GitFileMode.Directory && _knownIds.Contains(child.Id))
        {
            child = child with { Directory = OpenDirectory(child.Id) };
            parent.Children[name] = child;
        }

        return child.Directory;
    }

    private bool IsLfsPointer(Node file) =>
        file.Blob is { } source ? source.Memory is { } content && LfsPointer.IsPointer(content.Span)
        : _knownIds.Contains(file.Id) && LfsPointer.IsPointer(_repository!.ReadBlob(file.Id).Content.Span);

    private static IEnumerable<GitPath> Split(ReadOnlyMemory<byte> path)
    {
        int separator;
        while ((separator = path.Span.IndexOf((byte)'/')) >= 0)
        {
            yield return new GitPath(path[..separator]);
            path = path[(separator + 1)..];
        }

        yield return new GitPath(path);
    }

    private static void ValidateFileMode(GitFileMode mode)
    {
        if (mode is not (GitFileMode.File or GitFileMode.Executable or GitFileMode.SymbolicLink))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Only files and symbolic links have a content.");
        }
    }

    /// <summary>Checks that the path is safe and free, without changing anything. Avoids reading a content for nothing.</summary>
    private void CheckPath(GitPath path, GitFileMode mode)
    {
        lock (_lock)
        {
            CheckPathCore(path, mode);
        }
    }

    /// <param name="path">The path.</param>
    /// <param name="mode">What will have this path.</param>
    /// <param name="canReplace">Whether a file can already have this path.</param>
    /// <param name="isRemoval">Whether anything can already have this path.</param>
    /// <returns>The file that has this path, if any.</returns>
    private Node? CheckPathCore(GitPath path, GitFileMode mode, bool canReplace = false, bool isRemoval = false)
    {
        DirectoryNode? directory = _root;
        var rest = path.Memory;
        for (var depth = 1; ; depth++)
        {
            var separator = rest.Span.IndexOf((byte)'/');
            var isLast = separator < 0;
            var name = new GitPath(isLast ? rest : rest[..separator]);
            if (!TreeNameRules.IsAllowed(name.Bytes, isLast ? mode : GitFileMode.Directory))
            {
                throw new ArgumentException($"The path '{path}' is refused: '{name}' is empty or dangerous.", nameof(path));
            }

            if (depth > MaxDepth)
            {
                throw new ArgumentException($"The path has more than {MaxDepth} levels, which Git refuses.", nameof(path));
            }

            Node? existing = null;
            if (directory is not null && directory.Children.TryGetValue(name, out var child))
            {
                var isReplaceable = isRemoval || (isLast && canReplace && child.Mode is not (GitFileMode.Directory or GitFileMode.Submodule));
                directory = isLast ? null : Open(directory, name, child);
                if (directory is null && !isReplaceable)
                {
                    throw new ArgumentException($"The path '{path}' conflicts with another one.", nameof(path));
                }

                existing = child;
            }
            else
            {
                directory = null;
            }

            if (isLast)
            {
                return existing;
            }

            rest = rest[(separator + 1)..];
        }
    }

    private void AddNode(GitPath path, GitFileMode mode, ObjectId id, ObjectSource? blob)
    {
        lock (_lock)
        {
            // Checked again because another path may have been added while a content was being read.
            CheckPathCore(path, mode);
            AddNodeCore(path, new Node(null, mode, id, blob));
        }
    }

    private void AddNodeCore(GitPath path, Node node)
    {
        // Copied because the memory of the path belongs to the caller.
        ReadOnlyMemory<byte> rest = path.Bytes.ToArray();
        var directory = _root;
        int separator;
        while ((separator = rest.Span.IndexOf((byte)'/')) >= 0)
        {
            var name = new GitPath(rest[..separator]);
            if (!directory.Children.TryGetValue(name, out var child))
            {
                // A directory that was removed is known nevertheless: its files are not sent again.
                var created = directory.Original.TryGetValue(name, out var original) && original.Mode == GitFileMode.Directory
                    ? OpenDirectory(original.Id, isEmpty: true)
                    : new DirectoryNode();
                child = new Node(created, GitFileMode.Directory, default, null);
                directory.Children.Add(name, child);
            }

            directory.IsChanged = true;
            directory = Open(directory, name, child)!;
            rest = rest[(separator + 1)..];
        }

        directory.IsChanged = true;
        directory.Children[new GitPath(rest)] = node;
    }

    private async ValueTask<ObjectId> ComputeIdAsync(
        long length, Func<CancellationToken, ValueTask<Stream>> open, CancellationToken cancellationToken)
    {
        using var hasher = new ObjectHasher(_algorithm);
        ObjectHeader.Append(hasher, GitObjectType.Blob, length);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var remaining = length;
            var stream = await open(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                int read;
                while (remaining >= 0 && (read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    remaining -= read;
                    hasher.Append(buffer.AsSpan(0, read));
                }
            }

            return remaining == 0
                ? hasher.Finish()
                : throw new IOException($"The content does not have the {length} bytes that were announced.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <param name="Directory">The content of a directory, or null if it was not read.</param>
    /// <param name="Mode">What this is.</param>
    /// <param name="Id">The object, except for a directory that has changed.</param>
    /// <param name="Blob">The content of a new file.</param>
    private readonly record struct Node(DirectoryNode? Directory, GitFileMode Mode, ObjectId Id, ObjectSource? Blob);

    private sealed class DirectoryNode
    {
        public Dictionary<GitPath, Node> Children { get; } = [];

        /// <summary>What the directory contained in the original commit.</summary>
        public Dictionary<GitPath, GitTreeEntry> Original { get; } = [];

        public bool IsChanged { get; set; } = true;
    }
}
