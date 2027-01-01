using System.Buffers;
using GitEngineSharp.Attributes;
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
/// <para>
/// Contents are stored as they are given: line endings and encodings are not converted. But a file that the ".gitattributes" files of the tree
/// assign to a filter is refused, since the filter is not run, unless <see cref="GitRepositoryOptions"/> ignores it. "filter=lfs" is Git LFS, for
/// which a pointer is accepted. Any other name is an external filter, even if Git would ignore it for lack of a definition: there is no
/// configuration here to tell. Files that are the same as in the original commit are not concerned.
/// </para>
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
    private readonly GitRepositoryOptions _options;

    // The objects of the merge from which the builder was created, if any.
    private readonly IReadOnlyCollection<ObjectSource> _merged = [];

    // What is known to be in the tree of this commit: it will not be sent again.
    private readonly HashSet<ObjectId> _knownIds = [];

    // The directories of this commit that were read, by ID.
    private readonly Dictionary<ObjectId, IReadOnlyDictionary<GitPath, GitTreeEntry>> _originals = [];

    // The new contents, including those that were removed since.
    private readonly Dictionary<ObjectId, ObjectSource> _blobs = [];

    // The attributes of the tree in its current state, or null if they must be read again.
    private AttributeReader? _attributes;

    /// <summary>Creates an empty tree.</summary>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <param name="options">What to do with files that need Git LFS or an external filter. By default, they are refused.</param>
    public GitTreeBuilder(GitHashAlgorithm algorithm = GitHashAlgorithm.Sha1, GitRepositoryOptions? options = null)
    {
        _ = ObjectId.GetByteLength(algorithm);
        _algorithm = algorithm;
        _options = options ?? new GitRepositoryOptions();
    }

    private GitTreeBuilder(GitRepository repository, ObjectId treeId, GitRepositoryOptions options, IReadOnlyCollection<ObjectSource> merged)
        : this(repository.HashAlgorithm, options)
    {
        _merged = merged;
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
    /// <param name="options">What to do with files that need Git LFS or an external filter. By default, they are refused.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A builder that contains all the files of the commit.</returns>
    /// <exception cref="GitObjectNotFoundException">An object is not in the repository.</exception>
    /// <exception cref="GitException">
    /// The object is not a commit, or its root directory contains a dangerous name. The same applies to other directories when they are
    /// changed.
    /// </exception>
    public static GitTreeBuilder FromCommit(
        GitRepository repository, ObjectId commitId, GitRepositoryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return new GitTreeBuilder(repository, repository.ReadCommit(commitId, cancellationToken).TreeId, options ?? new GitRepositoryOptions(), []);
    }

    /// <summary>Starts from the result of a merge, in order to solve its conflicts: its files can contain conflict markers.</summary>
    /// <param name="merge">The merge. Its repository must not be disposed before the last build.</param>
    /// <param name="options">What to do with files that need Git LFS or an external filter. By default, they are refused.</param>
    /// <returns>A builder that contains all the files of the merge. The tree that it builds also has the objects of the merge that it still uses.</returns>
    /// <exception cref="GitException">The root directory contains a dangerous name. The same applies to other directories when they are changed.</exception>
    public static GitTreeBuilder FromMerge(GitTreeMerge merge, GitRepositoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(merge);
        return new GitTreeBuilder(merge.Repository, merge.TreeId, options ?? new GitRepositoryOptions(), merge.Tree.Objects);
    }

    /// <summary>
    /// Whether a file with any content can have this path. False if the original commit stores it with Git LFS, or if the current
    /// ".gitattributes" files assign it to a filter: only the original content, or another pointer for Git LFS, is then accepted, unless
    /// <see cref="GitRepositoryOptions"/> ignores the feature. Symbolic links have no filter. Nothing is changed, and other obstacles are not
    /// looked for, not even unreadable data in the original commit. What must be read is in the memory of the repository.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>Whether nothing unsupported prevents it.</returns>
    public bool IsAddFileSupported(GitPath path)
    {
        lock (_lock)
        {
            try
            {
                return CheckFilters(path, content: null, id: null).IsSupported;
            }
            catch (GitException)
            {
                // Adding the file will report it.
                return true;
            }
        }
    }

    /// <summary>Adds a file whose content is in memory.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="content">The content. For a symbolic link, the path of its target.</param>
    /// <param name="mode">A file, an executable file or a symbolic link.</param>
    /// <returns>The ID of the content.</returns>
    /// <exception cref="ArgumentException">The path is refused, or conflicts with another one.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The file needs Git LFS or an external filter. See <see cref="IsAddFileSupported"/>.
    /// </exception>
    /// <exception cref="GitObjectNotFoundException">A ".gitattributes" file that applies to the path is not in the repository.</exception>
    /// <exception cref="GitHashCollisionException">The content is part of a SHA-1 collision attack.</exception>
    public ObjectId AddFile(GitPath path, ReadOnlyMemory<byte> content, GitFileMode mode = GitFileMode.File)
    {
        ValidateFileMode(mode);
        CheckPath(path, mode);
        var blob = GitBlob.Create(content, _algorithm);
        AddNode(path, mode, ObjectSource.FromObject(blob));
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
    /// The file needs Git LFS or an external filter. See <see cref="IsAddFileSupported"/>.
    /// </exception>
    /// <exception cref="GitObjectNotFoundException">A ".gitattributes" file that applies to the path is not in the repository.</exception>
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
            var newMode = mode ?? (existing?.Mode == GitFileMode.Executable ? GitFileMode.Executable : GitFileMode.File);
            ThrowIfFiltered(path, newMode, content, blob.Id);
            AddNodeCore(path, new Node(null, newMode, blob.Id));
            _blobs[blob.Id] = ObjectSource.FromObject(blob);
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

            var (parent, lastName) = parents[^1];
            if (parent.Children[lastName].Mode == GitFileMode.Directory || AttributeReader.IsAttributesFile(path))
            {
                _attributes = null;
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
    /// in the same directory, will not be sent again. The protection of files stored with Git LFS still applies.
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
            _root.Children.Clear();
            _root.IsChanged = true;
            _attributes = null;
        }
    }

    /// <summary>Adds a file whose content is read as a stream, without being held in memory unless it is very small.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="length">The exact size of the content, in bytes.</param>
    /// <param name="open">
    /// Opens the content from its beginning. Called once now, to compute the ID, then each time the content is sent or
    /// stored, if it is not held in memory. The streams are disposed after use.
    /// </param>
    /// <param name="mode">A file, an executable file or a symbolic link.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The ID of the content.</returns>
    /// <exception cref="ArgumentException">The path is refused, or conflicts with another one.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// The file needs Git LFS or an external filter. See <see cref="IsAddFileSupported"/>.
    /// </exception>
    /// <exception cref="GitObjectNotFoundException">A ".gitattributes" file that applies to the path is not in the repository.</exception>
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

        // What must be read again to look for filters is kept: pointers of Git LFS and attributes files.
        using var copy = length < LfsPointer.MaxLength || (AttributeReader.IsAttributesFile(path) && length < AttributeFile.MaxLength) ? new MemoryStream() : null;
        var id = await ComputeIdAsync(length, open, copy, cancellationToken).ConfigureAwait(false);
        AddNode(path, mode, copy is null ? ObjectSource.FromStream(id, length, open) : ObjectSource.FromObject(GitBlob.Create(copy.ToArray(), _algorithm)));
        return id;
    }

    /// <summary>Adds an entry whose object already exists in the repository that will receive the tree.</summary>
    /// <param name="path">The path of the entry.</param>
    /// <param name="mode">What the entry is. For a submodule, the ID is that of its commit.</param>
    /// <param name="id">
    /// The ID of the existing object. Its presence is not checked, nor whether it should be stored with a filter such as Git LFS. But if it is
    /// a ".gitattributes" file, files with a new content cannot be added where it applies unless this builder or its repository has the object.
    /// </param>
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

        lock (_lock)
        {
            CheckPathCore(path, mode);
            AddNodeCore(path, new Node(null, mode, id));
        }
    }

    /// <summary>
    /// Whether <see cref="Build"/> can work with the current files. False if a new or changed file needs Git LFS or an external filter, that a
    /// ".gitattributes" file added after it can require. No network access.
    /// </summary>
    public bool IsBuildSupported
    {
        get
        {
            lock (_lock)
            {
                try
                {
                    return CheckTree().IsSupported;
                }
                catch (GitException)
                {
                    // Building the tree will report it.
                    return true;
                }
            }
        }
    }

    /// <summary>Creates the trees. The builder can then be completed and used again.</summary>
    /// <returns>The root directory and the objects it needs.</returns>
    /// <exception cref="GitFeatureNotSupportedException">
    /// A new or changed file needs Git LFS or an external filter. See <see cref="IsBuildSupported"/>.
    /// </exception>
    /// <exception cref="GitObjectNotFoundException">A ".gitattributes" file that applies to such a file is not in the repository.</exception>
    public GitTreeSnapshot Build()
    {
        lock (_lock)
        {
            CheckTree().ThrowIfUnsupported();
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
                AddObject(child.Id, _blobs.GetValueOrDefault(child.Id));
            }
        }

        IReadOnlyCollection<ObjectSource> created = _merged.Count == 0
            ? objects.Values
            : Merging.TreeObjects.FindUsed(root!, [.. objects.Values, .. _merged], CancellationToken.None);
        return new GitTreeSnapshot(root!, created, isUnchanged: root!.Id == _originalId);

        void AddObject(ObjectId id, ObjectSource? source)
        {
            if (source is not null && !_knownIds.Contains(id))
            {
                objects.TryAdd(id, source);
            }
        }
    }

    /// <summary>Reads a directory of the original commit, in order to change it.</summary>
    private DirectoryNode OpenDirectory(ObjectId id)
    {
        var directory = new DirectoryNode { IsChanged = false, Original = ReadOriginal(id) };
        foreach (var entry in _repository!.ReadTree(id).Entries)
        {
            if (!TreeNameRules.IsAllowed(entry.Name.Bytes, entry.Mode)
                || !directory.Children.TryAdd(entry.Name, new Node(null, entry.Mode, entry.Id)))
            {
                throw new GitInvalidDataException(
                    $"The tree {id} cannot be changed: it contains '{UntrustedText.Neutralize(entry.Name.ToString())}', which is dangerous or duplicated.");
            }
        }

        return directory;
    }

    /// <summary>Reads what a directory of the original commit contains, whatever the names. All of it is then known.</summary>
    private IReadOnlyDictionary<GitPath, GitTreeEntry> ReadOriginal(ObjectId id)
    {
        if (!_originals.TryGetValue(id, out var original))
        {
            var entries = new Dictionary<GitPath, GitTreeEntry>();
            foreach (var entry in _repository!.ReadTree(id).Entries)
            {
                entries[entry.Name] = entry;
                _knownIds.Add(entry.Id);
            }

            original = entries;
            _originals.Add(id, original);
        }

        return original;
    }

    /// <summary>
    /// Creates an empty directory. If the original commit had one there, its files are known nevertheless: they are not sent again.
    /// </summary>
    private DirectoryNode CreateDirectory(DirectoryNode parent, GitPath name) =>
        parent.Original.TryGetValue(name, out var original) && original.Mode == GitFileMode.Directory
            ? new DirectoryNode { Original = ReadOriginal(original.Id) }
            : new DirectoryNode();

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

    /// <summary>Tells whether a file can have a content: it would otherwise be stored without the filter that it needs.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="content">The new content, or null if it is unknown.</param>
    /// <param name="id">Its ID, or null if it is unknown.</param>
    private OperationSupport CheckFilters(GitPath path, ReadOnlyMemory<byte>? content, ObjectId? id)
    {
        var support = new OperationSupport(_options);
        var isLfsContent = content is { } known && LfsPointer.IsStoredAsIs(known.Span);
        if (FindOriginalFile(path) is { } originalId)
        {
            if (originalId == id)
            {
                return support;
            }

            if (!isLfsContent
                && _repository!.Objects.Read(originalId, CancellationToken.None) is { } original
                && LfsPointer.IsPointer(original.Content.Span))
            {
                support.Require(GitFeature.Lfs, $"the content of '{path}'");
            }
        }

        // An attributes file can apply to itself. The new content matters then, not the current one: only the whole tree can tell.
        if (support.IsSupported && !AttributeReader.IsAttributesFile(path))
        {
            CheckAttributes(support, path, isLfsContent);
        }

        return support;
    }

    private void ThrowIfFiltered(GitPath path, GitFileMode mode, ReadOnlyMemory<byte>? content, ObjectId id)
    {
        // Git does not convert symbolic links.
        if (mode != GitFileMode.SymbolicLink)
        {
            CheckFilters(path, content, id).ThrowIfUnsupported();
        }
    }

    /// <summary>Tells whether all the new or changed files can be stored without a filter.</summary>
    private OperationSupport CheckTree()
    {
        var support = new OperationSupport(_options);
        var directories = new Stack<(DirectoryNode Directory, byte[] Prefix)>([(_root, [])]);
        while (support.IsSupported && directories.TryPop(out var current))
        {
            foreach (var (name, node) in current.Directory.Children)
            {
                var path = new GitPath((byte[])[.. current.Prefix, .. name.Bytes]);
                if (node.Directory is { IsChanged: true } directory)
                {
                    directories.Push((directory, [.. path.Bytes, (byte)'/']));
                }
                else if (_blobs.TryGetValue(node.Id, out var blob)
                    && node.Mode is GitFileMode.File or GitFileMode.Executable
                    && FindOriginalFile(path) != node.Id)
                {
                    CheckAttributes(support, path, blob.Memory is { } content && LfsPointer.IsStoredAsIs(content.Span));
                }
            }
        }

        return support;
    }

    /// <summary>Records that the attributes assign a file to a filter.</summary>
    private void CheckAttributes(OperationSupport support, GitPath path, bool isLfsContent)
    {
        if (_options.IsIgnored(GitFeature.Lfs) && _options.IsIgnored(GitFeature.ExternalFilter))
        {
            return;
        }

        _attributes ??= new AttributeReader(ReadAttributes);
        FilterAttribute.Check(_attributes.Get(path)[FilterAttribute.Name], path, isLfsContent, _ => true, support);
    }

    /// <summary>Reads an attributes file of the tree in its current state, or returns null if there is none. Like Git, ignores its mode.</summary>
    /// <exception cref="GitObjectNotFoundException">The file exists, but its content is unknown.</exception>
    private AttributeContent? ReadAttributes(GitPath path)
    {
        var directory = _root;
        IReadOnlyDictionary<GitPath, GitTreeEntry>? unopened = null;
        Node node = default;
        foreach (var name in Split(path.Memory))
        {
            if (directory is not null)
            {
                if (!directory.Children.TryGetValue(name, out node))
                {
                    return null;
                }
            }
            else if (unopened is not null && unopened.TryGetValue(name, out var entry))
            {
                node = new Node(null, entry.Mode, entry.Id);
            }
            else
            {
                return null;
            }

            directory = node.Directory;
            unopened = directory is null && node.Mode == GitFileMode.Directory && _knownIds.Contains(node.Id) ? ReadOriginal(node.Id) : null;
        }

        if (node.Mode is GitFileMode.Directory or GitFileMode.Submodule)
        {
            return null;
        }

        var blob = _blobs.GetValueOrDefault(node.Id);
        if (blob is { Memory: null, Length: >= AttributeFile.MaxLength })
        {
            // Too large: Git ignores it.
            return null;
        }

        var content = blob?.Memory
            ?? _repository?.Objects.Read(node.Id, CancellationToken.None)?.Content
            ?? throw new GitObjectNotFoundException(node.Id);
        return new AttributeContent(content, IsObject: true);
    }

    /// <summary>Finds what the original commit has at a path, whatever was removed since. Null if this is not a file.</summary>
    private ObjectId? FindOriginalFile(GitPath path)
    {
        if (_originalId is not { } rootId)
        {
            return null;
        }

        var entry = new GitTreeEntry(path, GitFileMode.Directory, rootId);
        foreach (var name in Split(path.Memory))
        {
            if (entry.Mode != GitFileMode.Directory || !ReadOriginal(entry.Id).TryGetValue(name, out entry))
            {
                return null;
            }
        }

        return entry.Mode is GitFileMode.File or GitFileMode.Executable ? entry.Id : null;
    }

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

    private void AddNode(GitPath path, GitFileMode mode, ObjectSource blob)
    {
        lock (_lock)
        {
            // Checked again because another path may have been added while a content was being read.
            CheckPathCore(path, mode);
            ThrowIfFiltered(path, mode, blob.Memory, blob.Id);
            AddNodeCore(path, new Node(null, mode, blob.Id));

            // The last source is the most likely to be still readable, and memory always is.
            if (blob.Memory is not null || _blobs.GetValueOrDefault(blob.Id)?.Memory is null)
            {
                _blobs[blob.Id] = blob;
            }
        }
    }

    private void AddNodeCore(GitPath path, Node node)
    {
        // Copied because the memory of the path belongs to the caller.
        var names = Split(path.Bytes.ToArray()).ToList();
        var parents = new List<DirectoryNode> { _root };
        while (parents.Count < names.Count
            && parents[^1].Children.TryGetValue(names[parents.Count - 1], out var child)
            && Open(parents[^1], names[parents.Count - 1], child) is { } directory)
        {
            parents.Add(directory);
        }

        // All the directories to create are read before the first one is attached: a failure changes nothing.
        var existingCount = parents.Count;
        while (parents.Count < names.Count)
        {
            parents.Add(CreateDirectory(parents[^1], names[parents.Count - 1]));
        }

        for (var i = existingCount; i < parents.Count; i++)
        {
            parents[i - 1].Children.Add(names[i - 1], new Node(parents[i], GitFileMode.Directory, default));
        }

        parents.ForEach(d => d.IsChanged = true);
        parents[^1].Children[names[^1]] = node;
        if (node.Mode == GitFileMode.Directory || AttributeReader.IsAttributesFile(path))
        {
            _attributes = null;
        }
    }

    private async ValueTask<ObjectId> ComputeIdAsync(
        long length, Func<CancellationToken, ValueTask<Stream>> open, Stream? copy, CancellationToken cancellationToken)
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
                    copy?.Write(buffer.AsSpan(0, read));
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
    private readonly record struct Node(DirectoryNode? Directory, GitFileMode Mode, ObjectId Id);

    private sealed class DirectoryNode
    {
        public Dictionary<GitPath, Node> Children { get; } = [];

        /// <summary>What the directory contained in the original commit.</summary>
        public IReadOnlyDictionary<GitPath, GitTreeEntry> Original { get; init; } = new Dictionary<GitPath, GitTreeEntry>();

        public bool IsChanged { get; set; } = true;
    }
}
