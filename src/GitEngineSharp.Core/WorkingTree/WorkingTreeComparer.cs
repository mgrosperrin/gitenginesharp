using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Compares the entries of an index with the working tree, like "git diff-files". A content is only read if the properties of the file are
/// not conclusive. Several threads can use it, for a single operation.
/// </summary>
internal sealed class WorkingTreeComparer
{
    private readonly DiskRepository _repository;
    private readonly StagingIndex _index;
    private readonly WorkingTreeFiles _files;
    private readonly FileComparer _comparer;
    private readonly ContentComparer _contents;
    private readonly SubmoduleSettings _submodules;

    /// <param name="repository">The repository, which must have a working tree.</param>
    /// <param name="objects">Its objects.</param>
    /// <param name="index">The index, which must not change during the comparison.</param>
    /// <param name="readHeadTree">Reads the tree of the last commit, or gives null if there is none.</param>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public WorkingTreeComparer(DiskRepository repository, IObjectStore objects, StagingIndex index, Func<GitTree?> readHeadTree)
    {
        (_repository, _index) = (repository, index);
        _files = new WorkingTreeFiles(repository.WorkTree ?? throw new ArgumentException("The repository has no working tree.", nameof(repository)));
        _comparer = new FileComparer(repository.Configuration);
        _contents = new ContentComparer(repository, objects, index, _files);
        _submodules = new SubmoduleSettings(repository, objects, index, _files, readHeadTree);
    }

    /// <summary>Compares an entry with the file at its path.</summary>
    /// <param name="entry">An entry of the index. For a conflict, only the mode of the file is given.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The file changed, and it needs a filter or an encoding that is not supported.</exception>
    /// <exception cref="GitException">The attributes of the file, the submodule or its settings are invalid.</exception>
    public FileChange Compare(IndexEntry entry, CancellationToken cancellationToken)
    {
        // The user has asked not to look at the file.
        if (entry.Stage == 0 && (entry.IsAssumedValid || entry.IsSkippedInWorkTree))
        {
            return new FileChange(GitFileStatus.Unchanged, entry.Mode);
        }

        var ignored = entry is { Stage: 0, Mode: GitFileMode.Submodule } ? _submodules.Get(entry.Path) : IgnoredSubmoduleChanges.None;
        if (ignored == IgnoredSubmoduleChanges.All)
        {
            return new FileChange(GitFileStatus.Unchanged, entry.Mode);
        }

        if (_files.Read(entry.Path) is not { } file)
        {
            return new FileChange(GitFileStatus.Deleted, GitFileMode.None);
        }

        try
        {
            var change = file.Mode == GitFileMode.Directory ? CompareDirectory(entry, ignored) : CompareFile(entry, file, cancellationToken);
            return change.Status == GitFileStatus.Deleted ? change
                : entry.Stage != 0 ? change with { Status = GitFileStatus.Conflicted }
                : entry.IsIntentToAdd ? change with { Status = GitFileStatus.Added }
                : change;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // It has just been deleted.
            return new FileChange(GitFileStatus.Deleted, GitFileMode.None);
        }
    }

    private static bool IsFile(GitFileMode mode) => mode is GitFileMode.File or GitFileMode.Executable;

    private FileChange CompareFile(IndexEntry entry, FileState file, CancellationToken cancellationToken)
    {
        var mode = _comparer.GetStoredMode(entry.Mode, file.Mode);
        if (entry.Stage != 0 || entry.IsIntentToAdd)
        {
            return new FileChange(GitFileStatus.Modified, mode);
        }

        if (entry.Mode != mode)
        {
            return new FileChange(IsFile(entry.Mode) && IsFile(mode) ? GitFileStatus.Modified : GitFileStatus.TypeChanged, mode);
        }

        var comparison = _comparer.Compare(_index, entry, file);
        if (comparison == FileComparison.Same)
        {
            return new FileChange(GitFileStatus.Unchanged, mode);
        }

        return _contents.Compare(entry, file, comparison == FileComparison.DifferentSize, cancellationToken) switch
        {
            ContentComparison.Same => new FileChange(GitFileStatus.Unchanged, mode) { VerifiedStamp = file.Stamp },
            ContentComparison.SameWithoutFilter => new FileChange(GitFileStatus.Unchanged, mode),
            _ => new FileChange(GitFileStatus.Modified, mode),
        };
    }

    private FileChange CompareDirectory(IndexEntry entry, IgnoredSubmoduleChanges ignored)
    {
        var path = _files.GetFullPath(entry.Path);
        var location = NestedRepository.Find(path, _repository);
        if (entry.Mode != GitFileMode.Submodule)
        {
            // Without a commit, the other repository could not be a submodule: only the file is missing.
            return location is not null && NestedRepository.ReadHead(location) is not null
                ? new FileChange(GitFileStatus.TypeChanged, GitFileMode.Submodule)
                : new FileChange(GitFileStatus.Deleted, GitFileMode.None);
        }

        if (location is null)
        {
            return NestedRepository.HasGitEntry(path)
                ? throw new GitInvalidDataException($"The repository of the submodule '{UntrustedText.Neutralize(entry.Path.ToString())}' is invalid.")
                : new FileChange(GitFileStatus.Unchanged, GitFileMode.Submodule);
        }

        var head = NestedRepository.ReadHead(location);
        var status = head is not null && head != entry.Id ? GitFileStatus.Modified
            : ignored == IgnoredSubmoduleChanges.Dirty ? GitFileStatus.Unchanged
            : GitFileStatus.NotExamined;
        return new FileChange(status, GitFileMode.Submodule);
    }
}
