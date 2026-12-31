using System.Buffers;
using GitEngineSharp.Hashing;
using GitEngineSharp.Objects;

namespace GitEngineSharp;

/// <summary>Builds a complete tree in memory, without a disk. Files can be added concurrently.</summary>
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
    private readonly Dictionary<ObjectId, ObjectSource> _blobs = [];

    /// <summary>Creates an empty tree.</summary>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    public GitTreeBuilder(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1)
    {
        _ = ObjectId.GetByteLength(algorithm);
        _algorithm = algorithm;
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
        var trees = new Dictionary<ObjectId, ObjectSource>();
        GitTree? root = null;

        // From the deepest directories to the root, without recursion: the depth comes from the caller.
        var directories = new List<DirectoryNode> { _root };
        for (var i = 0; i < directories.Count; i++)
        {
            directories.AddRange(directories[i].Children.Values.Select(c => c.Directory).OfType<DirectoryNode>());
        }

        var ids = new Dictionary<DirectoryNode, ObjectId>(directories.Count);
        for (var i = directories.Count - 1; i >= 0; i--)
        {
            root = GitTree.Create(
                directories[i].Children.Select(c => c.Value.Directory is { } child
                    ? new GitTreeEntry(c.Key, GitFileMode.Directory, ids[child])
                    : new GitTreeEntry(c.Key, c.Value.Mode, c.Value.Id)),
                _algorithm);
            ids.Add(directories[i], root.Id);
            trees.TryAdd(root.Id, ObjectSource.FromObject(root));
        }

        return new GitTreeSnapshot(root!, [.. trees.Values, .. _blobs.Values]);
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

    private void CheckPathCore(GitPath path, GitFileMode mode)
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

            if (directory is not null && directory.Children.TryGetValue(name, out var child))
            {
                if (isLast || child.Directory is null)
                {
                    throw new ArgumentException($"The path '{path}' conflicts with another one.", nameof(path));
                }

                directory = child.Directory;
            }
            else
            {
                directory = null;
            }

            if (isLast)
            {
                return;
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
            AddNodeCore(path, mode, id);
            if (blob is not null)
            {
                _blobs.TryAdd(id, blob);
            }
        }
    }

    private void AddNodeCore(GitPath path, GitFileMode mode, ObjectId id)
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
                child = new Node(new DirectoryNode(), GitFileMode.Directory, default);
                directory.Children.Add(name, child);
            }

            directory = child.Directory!;
            rest = rest[(separator + 1)..];
        }

        directory.Children.Add(new GitPath(rest), new Node(null, mode, id));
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

    private readonly record struct Node(DirectoryNode? Directory, GitFileMode Mode, ObjectId Id);

    private sealed class DirectoryNode
    {
        public Dictionary<GitPath, Node> Children { get; } = [];
    }
}
