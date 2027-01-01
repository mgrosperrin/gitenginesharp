using GitEngineSharp.Features;
using GitEngineSharp.Ignoring;
using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Copies the state of files to the index, like "git add". The paths are chosen first, and nothing changes if one of them cannot be added.
/// </summary>
internal sealed class IndexAdder
{
    private readonly DiskRepository _repository;
    private readonly StagingIndex _index;
    private readonly bool _includesIgnored;
    private readonly WorkingTreeFiles _files;
    private readonly FileComparer _comparer;
    private readonly PathSpelling _spelling;
    private readonly SubmoduleSettings _submodules;
    private readonly Dictionary<GitPath, IgnoreDirectory> _rules = [];
    private readonly SortedDictionary<GitPath, Change> _changes = [];
    private readonly List<GitPath> _missing = [];
    private readonly List<GitPath> _ignored = [];

    private IndexAdder(DiskRepository repository, DiskObjectStore objects, StagingIndex index, bool includesIgnored)
    {
        (_repository, _index, _includesIgnored) = (repository, index, includesIgnored);
        _files = new WorkingTreeFiles(repository.WorkTree!);
        _comparer = new FileComparer(repository.Configuration);
        _spelling = new PathSpelling(repository, index, _files);

        // A submodule is only declared if its declaration can be committed with it.
        _submodules = new SubmoduleSettings(repository, objects, index, _files, () => null);
    }

    /// <summary>Adds files, and removes from the index those that no longer exist.</summary>
    /// <param name="repository">The repository, which must have a working tree.</param>
    /// <param name="objects">Its objects.</param>
    /// <param name="paths">Files and directories, or null for the whole working tree.</param>
    /// <param name="options">How to add them.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitException">A path cannot be added. The index has not changed.</exception>
    /// <exception cref="IOException">A file cannot be read or written. The index has not changed.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or written. The index has not changed.</exception>
    public static async Task<GitAddResult> AddAsync(
        DiskRepository repository, DiskObjectStore objects, IReadOnlyCollection<GitPath>? paths, GitAddOptions options, CancellationToken cancellationToken)
    {
        var selected = paths?.Select(WorkingTreePaths.Check).ToList();
        using var locked = IndexFile.Create(repository).Lock(cancellationToken);
        StatusReader.CheckSparse(repository, locked.Index);
        var adder = new IndexAdder(repository, objects, locked.Index, options.IncludesIgnoredFiles);
        if (selected is null)
        {
            adder.AddTracked(default, cancellationToken);
            adder.AddDirectory(default, cancellationToken);
        }

        foreach (var path in selected ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            adder.Add(path, cancellationToken);
        }

        WorkingTreePaths.ThrowIfAny(adder._missing, "These paths do not match any file");
        WorkingTreePaths.ThrowIfAny(
            adder._ignored, $"These paths are ignored by a \".gitignore\" file or another rule. To add them, use {nameof(GitAddOptions)}.{nameof(GitAddOptions.IncludesIgnoredFiles)}");
        var warnings = await adder.ApplyAsync(objects, cancellationToken).ConfigureAwait(false);
        locked.Commit(cancellationToken);
        return new GitAddResult(warnings);
    }

    private static GitException CreateError(GitPath path, string reason) => new($"'{WorkingTreePaths.Show(path)}' cannot be added: {reason}");

    private static bool IsFile(GitFileMode mode) => mode is GitFileMode.File or GitFileMode.Executable;

    /// <summary>Chooses what a path given by the application designates.</summary>
    private void Add(GitPath path, CancellationToken cancellationToken)
    {
        path = _spelling.GetActual(path);
        CheckParents(path);

        // The entry can have another spelling than the file, but only if both are really the same one.
        var stored = _spelling.GetStored(path);
        stored = _files.Read(stored) is null ? path : stored;
        if (_index.Find(stored) is { IsSkippedInWorkTree: true })
        {
            throw new GitFeatureNotSupportedException(GitFeature.SparseCheckout, $"the file '{stored}', which must not be in the working tree");
        }

        var isTracked = AddTracked(stored, cancellationToken);
        if (_files.Read(path) is not { } file)
        {
            if (!isTracked)
            {
                _missing.Add(path);
            }

            return;
        }

        if (WorkingTreePaths.FindEntry(_index, stored) is { } entry && (file.Mode != GitFileMode.Directory || entry.Mode == GitFileMode.Submodule))
        {
            return;
        }

        var parentRules = GetRules(path.GetDirectory());
        if (!_includesIgnored && parentRules.Find(path.GetName(), file.Mode == GitFileMode.Directory) is { IsNegated: false })
        {
            _ignored.Add(path);
        }
        else if (file.Mode != GitFileMode.Directory)
        {
            AddFile(path, file);
        }
        else if (IsNested(path))
        {
            AddRepository(path);
        }
        else
        {
            AddDirectory(path, cancellationToken);
        }
    }

    /// <summary>Like Git, refuses a path that is behind a symbolic link or in another repository.</summary>
    private void CheckParents(GitPath path)
    {
        for (var parent = path.GetDirectory(); !parent.IsEmpty; parent = parent.GetDirectory())
        {
            if (_index.Find(parent) is { Mode: GitFileMode.Submodule })
            {
                throw CreateError(path, $"it is in the submodule '{WorkingTreePaths.Show(parent)}'.");
            }

            var mode = _files.Read(parent)?.Mode;
            if (mode == GitFileMode.SymbolicLink)
            {
                throw CreateError(path, $"'{WorkingTreePaths.Show(parent)}' is a symbolic link.");
            }

            if (mode == GitFileMode.Directory && IsNested(parent))
            {
                throw CreateError(path, $"it is in another repository, '{WorkingTreePaths.Show(parent)}'.");
            }
        }
    }

    /// <summary>Whether a directory belongs to another repository. It does not if the index already contains some of its files.</summary>
    private bool IsNested(GitPath path) =>
        _index.GetEntries(_spelling.GetStored(path)).IsEmpty && NestedRepository.Find(_files.GetFullPath(path), _repository) is not null;

    private IgnoreDirectory GetRules(GitPath directory)
    {
        // From the root: the depth of the path is limited by the file system, since the directory exists.
        var missing = new Stack<GitPath>();
        var current = directory;
        IgnoreDirectory? rules;
        while (!_rules.TryGetValue(current, out rules) && !current.IsEmpty)
        {
            missing.Push(current);
            current = current.GetDirectory();
        }

        if (rules is null)
        {
            _rules.Add(default, rules = IgnoreDirectory.Open(_repository));
        }

        while (missing.TryPop(out var path))
        {
            _rules.Add(path, rules = rules.Enter(path.GetName()));
        }

        return rules;
    }

    /// <summary>Compares with the disk the entries of a file, or those inside a directory.</summary>
    /// <returns>Whether there were any.</returns>
    private bool AddTracked(GitPath path, CancellationToken cancellationToken)
    {
        var entry = path.IsEmpty ? null : WorkingTreePaths.FindEntry(_index, path);
        if (entry is not null)
        {
            Compare(entry);
        }

        var entries = _index.GetEntries(path);
        for (var i = 0; i < entries.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A conflict has several entries, among which one is enough.
            if (i == 0 || entries[i].Path != entries[i - 1].Path)
            {
                Compare(entries[i]);
            }
        }

        return entry is not null || entries.Length > 0;
    }

    private void Compare(IndexEntry entry)
    {
        // As in Git, the user has promised not to change the file.
        if (entry.IsAssumedValid || entry.IsSkippedInWorkTree)
        {
            return;
        }

        if (_files.Read(entry.Path) is not { } file)
        {
            _changes[entry.Path] = new Change(GitFileMode.None, entry.Path, default);
        }
        else if (file.Mode == GitFileMode.Directory)
        {
            CompareDirectory(entry);
        }
        else if (entry.Stage != 0 || _comparer.Compare(_index, entry, file) != FileComparison.Same)
        {
            AddFile(entry.Path, file);
        }
    }

    private void CompareDirectory(IndexEntry entry)
    {
        var path = _files.GetFullPath(entry.Path);
        var location = NestedRepository.Find(path, _repository);
        var head = location is null ? null : NestedRepository.ReadHead(location);
        if (entry.Mode != GitFileMode.Submodule)
        {
            if (head is null)
            {
                // Only the file is missing. What the directory contains is untracked.
                _changes[entry.Path] = new Change(GitFileMode.None, entry.Path, default);
            }
            else
            {
                AddRepository(entry.Path);
            }

            return;
        }

        if (location is null && NestedRepository.HasGitEntry(path))
        {
            throw CreateError(entry.Path, "the repository of this submodule is invalid.");
        }

        if (entry.Stage != 0 || (head is not null && head != entry.Id))
        {
            AddSubmodule(entry.Path, head);
        }
    }

    /// <summary>Chooses what the index does not have in a directory, or in the whole working tree.</summary>
    private void AddDirectory(GitPath path, CancellationToken cancellationToken)
    {
        var found = WorkingTreeWalker.WalkDirectory(_repository, _index, path, GetRules(path), _includesIgnored, cancellationToken);
        foreach (var file in found.Untracked.Concat(found.Ignored))
        {
            if (file.Bytes[^1] == '/')
            {
                AddRepository(new GitPath(file.Memory[..^1]));
            }
            else if (_files.Read(file) is { } state)
            {
                AddFile(file, state);
            }
        }
    }

    /// <summary>Chooses a file.</summary>
    /// <param name="path">Its path on the disk.</param>
    /// <param name="file">Its state.</param>
    private void AddFile(GitPath path, FileState file)
    {
        if (file.Mode != GitFileMode.SymbolicLink && file.Stamp.Size == 0 && SpecialFile.IsSpecial(_files.GetFullPath(path)))
        {
            throw CreateError(path, "it is neither a file, a symbolic link nor a directory.");
        }

        var stored = _spelling.GetStored(path);

        // In a conflict, our side tells whether the file is executable.
        var known = _index.Find(stored) ?? _index.Find(stored, stage: 2);
        Add(stored, new Change(_comparer.GetStoredMode(known?.Mode ?? GitFileMode.None, file.Mode), path, file));
    }

    private void AddRepository(GitPath path)
    {
        // Git only prints a warning, but nobody could then clone the result.
        if (!_submodules.Contains(path))
        {
            throw CreateError(path, "it is another repository, which \".gitmodules\" does not declare as a submodule. Declare it, or ignore it in \".gitignore\".");
        }

        var location = NestedRepository.Find(_files.GetFullPath(path), _repository);
        AddSubmodule(path, location is null ? null : NestedRepository.ReadHead(location));
    }

    private void AddSubmodule(GitPath path, ObjectId? head)
    {
        if (head is not { } id)
        {
            throw CreateError(path, "this repository has no commit yet.");
        }

        if (id.Algorithm != _index.Algorithm)
        {
            throw CreateError(path, "this repository uses another hash algorithm.");
        }

        Add(_spelling.GetStored(path), new Change(GitFileMode.Submodule, path, default) { Id = id });
    }

    private void Add(GitPath path, Change change) => _changes[path] = IndexEntryRules.IsAllowedPath(path, change.Mode)
        ? change
        : throw CreateError(path, "this path is not allowed, because it could be dangerous on some systems.");

    /// <summary>Stores the contents, then changes the index in memory.</summary>
    /// <returns>What Git would report without failing.</returns>
    private async Task<List<string>> ApplyAsync(DiskObjectStore objects, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var writer = new FileContentWriter(_repository, objects, _index, _files, warnings.Add);
        var support = new OperationSupport(_repository.Options);
        foreach (var (path, change) in _changes.Where(c => IsFile(c.Value.File.Mode)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.Check(path, change.Source, support);
        }

        support.ThrowIfUnsupported();
        var entries = new List<IndexEntry>();
        foreach (var (path, change) in _changes.Where(c => c.Value.Mode != GitFileMode.None))
        {
            var (id, hasIgnoredFilter) = change.Id is { } known ? (known, false)
                : await writer.WriteAsync(path, change.Source, change.File.Mode == GitFileMode.SymbolicLink, cancellationToken).ConfigureAwait(false);

            // If a filter was ignored, Git must still be able to see what it would change.
            entries.Add(new IndexEntry(path, change.Mode, id) { Stamp = hasIgnoredFilter ? default : change.File.Stamp });
        }

        foreach (var (path, _) in _changes.Where(c => c.Value.Mode == GitFileMode.None))
        {
            _index.Remove(path);
        }

        foreach (var entry in entries)
        {
            if (_index.Find(entry.Path) is { IsIntentToAdd: false } old && old.Mode == entry.Mode && old.Id == entry.Id)
            {
                // Only the properties of the file have changed: the known trees remain valid.
                _index.SetStamp(entry.Path, entry.Stamp);
            }
            else
            {
                _index.Add(entry);
            }
        }

        return warnings;
    }

    /// <summary>What to put in the index.</summary>
    /// <param name="Mode">The new mode, or none to remove the path.</param>
    /// <param name="Source">The path of the file, whose case can be different.</param>
    /// <param name="File">Its state, read before its content.</param>
    private sealed record Change(GitFileMode Mode, GitPath Source, FileState File)
    {
        /// <summary>The commit of a submodule, or null for a file.</summary>
        public ObjectId? Id { get; init; }
    }
}
