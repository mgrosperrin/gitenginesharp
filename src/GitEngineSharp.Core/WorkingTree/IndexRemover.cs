using System.Runtime.ExceptionServices;
using GitEngineSharp.Files;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>Removes files from the index and from the working tree, like "git rm".</summary>
internal sealed class IndexRemover
{
    private readonly GitRepository _repository;
    private readonly StagingIndex _index;
    private readonly GitRemoveOptions _options;
    private readonly WorkingTreeFiles _files;

    private IndexRemover(GitRepository repository, StagingIndex index, GitRemoveOptions options)
    {
        (_repository, _index, _options) = (repository, index, options);
        _files = new WorkingTreeFiles(repository.WorkingDirectory!);
    }

    /// <summary>Removes files. Everything is checked before the first one is deleted.</summary>
    /// <param name="repository">The repository, which must have a working tree.</param>
    /// <param name="paths">Files and directories.</param>
    /// <param name="options">What to remove.</param>
    /// <param name="cancellationToken">Cancels the operation, before the first deletion.</param>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitException">A path does not match any file, or changes would be lost. Nothing has changed.</exception>
    /// <exception cref="IOException">
    /// A file cannot be deleted. The index no longer contains those that were deleted before, and still contains the others.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be deleted, with the same consequences.</exception>
    public static void Remove(GitRepository repository, IReadOnlyCollection<GitPath> paths, GitRemoveOptions options, CancellationToken cancellationToken)
    {
        // With a final "/", only a directory is accepted.
        var selected = paths.Select(p => (WorkingTreePaths.Check(p), p.Bytes[^1] == '/')).ToList();
        using var locked = IndexFile.Create(repository.Disk!).Lock(cancellationToken);
        StatusReader.CheckSparse(repository.Disk!, locked.Index);
        var remover = new IndexRemover(repository, locked.Index, options);
        var entries = remover.Find(selected);
        remover.Check(entries, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var error = remover.Delete(entries);
        locked.Commit(CancellationToken.None);
        error?.Throw();
    }

    private static bool IsUnchanged(GitFileStatus status) => status is GitFileStatus.Unchanged or GitFileStatus.NotExamined;

    /// <summary>Gives the entries that the paths designate, one for each file.</summary>
    private List<IndexEntry> Find(List<(GitPath Path, bool IsDirectory)> paths)
    {
        var entries = new SortedDictionary<GitPath, IndexEntry>();
        var missing = new List<GitPath>();
        foreach (var (path, isDirectory) in paths)
        {
            var entry = WorkingTreePaths.FindEntry(_index, path);
            entry = isDirectory && entry is { Mode: not GitFileMode.Submodule } ? null : entry;
            var inside = _index.GetEntries(path);
            if (entry is not null)
            {
                entries[path] = entry;
            }
            else if (inside.IsEmpty)
            {
                missing.Add(path);
            }

            foreach (var other in inside)
            {
                entries.TryAdd(other.Path, other);
            }
        }

        WorkingTreePaths.ThrowIfAny(missing, "These paths do not match any file of the index");
        return [.. entries.Values];
    }

    private void Check(List<IndexEntry> entries, CancellationToken cancellationToken)
    {
        var skipped = entries.Find(e => e.IsSkippedInWorkTree);
        if (skipped is not null)
        {
            throw new GitFeatureNotSupportedException(GitFeature.SparseCheckout, $"the file '{skipped.Path}', which must not be in the working tree");
        }

        if (!_options.KeepsFiles)
        {
            if (entries.Find(e => e.Mode == GitFileMode.Submodule) is { } submodule)
            {
                throw new GitFeatureNotSupportedException(
                    GitFeature.Submodule, $"the path '{submodule.Path}'", $"Use {nameof(GitRemoveOptions)}.{nameof(GitRemoveOptions.KeepsFiles)}, then delete the directory.");
            }

            WorkingTreePaths.ThrowIfAny(
                [.. entries.Where(e => _files.Read(e.Path)?.Mode == GitFileMode.Directory).Select(e => e.Path)], "There is a directory in the place of these files");
        }

        if (!_options.LosesChanges)
        {
            CheckChanges(entries, cancellationToken);
        }
    }

    private bool ExistsBehindLink(GitPath path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Path.Exists(_files.GetFullPath(path));
        }

        for (var directory = path.GetDirectory(); !directory.IsEmpty; directory = directory.GetDirectory())
        {
            if (_files.Read(directory)?.Mode == GitFileMode.SymbolicLink)
            {
                return true;
            }
        }

        return false;
    }

    private void CheckChanges(List<IndexEntry> entries, CancellationToken cancellationToken)
    {
        var headTreeId = _repository.Head.TargetId is { } id ? _repository.ReadCommit(id, cancellationToken).TreeId : default(ObjectId?);
        var staged = IndexTreeComparer.Compare(headTreeId, _index, ReadTree, cancellationToken).Select(d => d.Path).ToHashSet();
        var comparer = new WorkingTreeComparer(
            _repository.Disk!, _repository.Objects, _index, () => headTreeId is { } tree ? ReadTree(tree, cancellationToken) : null);
        var (both, onlyStaged, onlyLocal) = (new List<GitPath>(), new List<GitPath>(), new List<GitPath>());
        foreach (var entry in entries.Where(e => e.Stage == 0))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // As in Git, nothing more is lost if the file no longer exists. A file behind a link is a change, as it is not that of the repository.
            // On Windows, so is one that would not exist there: a link of a hostile repository can designate a server, and is not followed.
            var file = _files.Read(entry.Path);
            if (file is null ? !ExistsBehindLink(entry.Path) : file.Value.Mode == GitFileMode.Directory && entry.Mode != GitFileMode.Submodule)
            {
                continue;
            }

            var isStaged = entry.IsIntentToAdd || staged.Contains(entry.Path);
            if (!isStaged && _options.KeepsFiles)
            {
                continue;
            }

            var isLocal = !IsUnchanged(comparer.Compare(entry, cancellationToken).Status);
            if (isLocal && isStaged)
            {
                if (!_options.KeepsFiles || !entry.IsIntentToAdd)
                {
                    both.Add(entry.Path);
                }
            }
            else if (!_options.KeepsFiles && (isLocal || isStaged))
            {
                (isLocal ? onlyLocal : onlyStaged).Add(entry.Path);
            }
        }

        const string Advice = $"To lose them, use {nameof(GitRemoveOptions)}.{nameof(GitRemoveOptions.LosesChanges)}";
        WorkingTreePaths.ThrowIfAny(both, $"These files have changes that neither the last commit nor the file on the disk contains. {Advice}");
        WorkingTreePaths.ThrowIfAny(onlyStaged, $"These files have changes in the index that are not committed. {Advice}");
        WorkingTreePaths.ThrowIfAny(onlyLocal, $"These files have changes that are not in the index. {Advice}");
    }

    private GitTree ReadTree(ObjectId id, CancellationToken cancellationToken)
    {
        // Git knows the empty tree even if it is not in the repository.
        var empty = GitTree.Create([], id.Algorithm);
        return id == empty.Id ? empty : _repository.ReadTree(id, cancellationToken);
    }

    /// <summary>Deletes the files, and removes from the index those that no longer exist.</summary>
    /// <returns>The error that has stopped the deletion, or null.</returns>
    private ExceptionDispatchInfo? Delete(List<IndexEntry> entries)
    {
        foreach (var entry in entries)
        {
            try
            {
                if (!_options.KeepsFiles && _files.Read(entry.Path) is not null)
                {
                    Delete(entry.Path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return ExceptionDispatchInfo.Capture(e);
            }

            _index.Remove(entry.Path);
        }

        return null;
    }

    /// <summary>Deletes a file that is not behind a link, contrary to Git, which then deletes a file that is not in the working tree.</summary>
    private void Delete(GitPath path)
    {
        var file = new FileInfo(_files.GetFullPath(path));
        FileRetry.Run(() =>
        {
            file.Refresh();
            if (OperatingSystem.IsWindows() && file.LinkTarget is null && file.Exists && file.IsReadOnly)
            {
                file.IsReadOnly = false;
            }

            // On Windows, a link to a directory is itself deleted as a directory.
            if (OperatingSystem.IsWindows() && file.Attributes != (FileAttributes)(-1) && file.Attributes.HasFlag(FileAttributes.Directory))
            {
                Directory.Delete(file.FullName);
            }
            else
            {
                File.Delete(file.FullName);
            }
        });
        EmptyDirectories.RemoveParents(file.FullName, path.Bytes.Count((byte)'/'));
    }
}
