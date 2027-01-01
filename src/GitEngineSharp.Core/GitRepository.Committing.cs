using GitEngineSharp.Committing;
using GitEngineSharp.Features;
using GitEngineSharp.Repositories;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp;

/// <content>Changes the index and creates commits.</content>
public sealed partial class GitRepository
{
    /// <summary>
    /// Whether the index can be changed by <see cref="AddAsync"/> and <see cref="AddAllAsync"/>. False if there is no working directory, a hook
    /// "post-index-change", or a setting of the index that is not supported. The files are not examined: one of them can still need such a feature.
    /// </summary>
    public bool IsAddSupported => IsSupported(IndexChangeSupport.CheckChange);

    /// <summary>
    /// Whether <see cref="RemoveAsync"/> can work. False in the same cases as <see cref="IsAddSupported"/>, or if Git would replace some objects
    /// by others.
    /// </summary>
    public bool IsRemoveSupported => IsSupported(d => IndexChangeSupport.CheckRemoval(d, References));

    /// <summary>
    /// Whether <see cref="CommitAsync"/> can work. False in the same cases as <see cref="IsRemoveSupported"/>, if there is another hook that
    /// "git commit" runs, or if the configuration asks for a signature or for another encoding than UTF-8.
    /// </summary>
    public bool IsCommitSupported => IsSupported(d => IndexChangeSupport.CheckCommit(d, References, amends: false));

    /// <summary>Copies the state of files to the index, for the next commit, like "git add". A file that no longer exists is removed from it.</summary>
    /// <param name="paths">
    /// Files and directories, from the root of the working directory. They are not patterns: "*" designates a file that has this name. A tracked
    /// file is accepted even if a rule ignores it.
    /// </param>
    /// <param name="options">How to add them, or null for the default choices.</param>
    /// <param name="cancellationToken">Cancels the operation. The index does not change.</param>
    /// <returns>What Git would report without failing.</returns>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsAddSupported"/> is false, or a file needs a filter. The index has not changed.
    /// </exception>
    /// <exception cref="GitException">
    /// There is no working directory, or a path cannot be added: it does not exist, is ignored, is behind a symbolic link or is another
    /// repository that is not a submodule. The index has not changed.
    /// </exception>
    /// <exception cref="IOException">A file cannot be read or written. The index has not changed.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or written. The index has not changed.</exception>
    public Task<GitAddResult> AddAsync(IEnumerable<GitPath> paths, GitAddOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return AddCoreAsync([.. paths], options, cancellationToken);
    }

    /// <summary>Copies the state of the whole working directory to the index, like "git add --all".</summary>
    /// <inheritdoc cref="AddAsync"/>
    public Task<GitAddResult> AddAllAsync(GitAddOptions? options = null, CancellationToken cancellationToken = default) =>
        AddCoreAsync(null, options, cancellationToken);

    /// <summary>Removes files from the index and from the working directory, like "git rm -r".</summary>
    /// <param name="paths">Files and directories, from the root of the working directory. Only the tracked files are removed.</param>
    /// <param name="options">What to remove, or null for the default choices.</param>
    /// <param name="cancellationToken">Cancels the operation, before the first deletion.</param>
    /// <returns>The operation.</returns>
    /// <exception cref="ArgumentException">A path is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsRemoveSupported"/> is false, or a path is a submodule whose files would be removed. Nothing has changed.
    /// </exception>
    /// <exception cref="GitException">
    /// There is no working directory, a path is not tracked, or changes that are not committed would be lost. Nothing has changed.
    /// </exception>
    /// <exception cref="IOException">
    /// A file cannot be read or deleted. The index no longer contains the files that were deleted before it, and still contains the others.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or deleted, with the same consequences.</exception>
    public async Task RemoveAsync(IEnumerable<GitPath> paths, GitRemoveOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var selected = paths.ToList();
        using var change = await BeginChangeAsync(d => IndexChangeSupport.CheckRemoval(d, References), cancellationToken).ConfigureAwait(false);
        IndexRemover.Remove(this, selected, options ?? new GitRemoveOptions(), cancellationToken);
    }

    /// <summary>Creates a commit from the index and moves the current branch to it, like "git commit". This also finishes a merge.</summary>
    /// <param name="message">
    /// The message, cleaned up according to "commit.cleanup". Null uses the one that the merge in progress has prepared or, to amend, the previous one.
    /// </param>
    /// <param name="options">How to create it, or null for the default choices.</param>
    /// <param name="cancellationToken">Cancels the operation, before the branch moves.</param>
    /// <returns>The commit.</returns>
    /// <exception cref="ArgumentException">The message contains NUL or invalid Unicode.</exception>
    /// <exception cref="GitFeatureNotSupportedException">
    /// <see cref="IsCommitSupported"/> is false or, to amend, there is a hook "post-rewrite" or notes to copy. Nothing has changed.
    /// </exception>
    /// <exception cref="GitException">
    /// The commit is not possible: conflicts are not resolved, nothing has changed, the message is empty, the author is not known, or another
    /// program has moved the branch. It has not been changed.
    /// </exception>
    /// <exception cref="IOException">
    /// A file cannot be read or written. If it is a file of the merge in progress that cannot be deleted, the branch has already moved: compare
    /// it with its previous position before trying again.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read, written or deleted, with the same consequences.</exception>
    public async Task<GitCommit> CommitAsync(string? message = null, GitCommitOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new GitCommitOptions();
        using var change = await BeginChangeAsync(d => IndexChangeSupport.CheckCommit(d, References, options.Amends), cancellationToken).ConfigureAwait(false);
        return await new CommitCreator(this, Disk!, (DiskObjectStore)Objects).CreateAsync(message, options, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GitAddResult> AddCoreAsync(IReadOnlyCollection<GitPath>? paths, GitAddOptions? options, CancellationToken cancellationToken)
    {
        using var change = await BeginChangeAsync(IndexChangeSupport.CheckChange, cancellationToken).ConfigureAwait(false);
        return await IndexAdder.AddAsync(Disk!, (DiskObjectStore)Objects, paths, options ?? new GitAddOptions(), cancellationToken).ConfigureAwait(false);
    }

    private bool IsSupported(Func<DiskRepository, OperationSupport> check)
    {
        try
        {
            return Disk is { WorkTree: not null } disk && check(disk).IsSupported;
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException)
        {
            // The methods will give the same error.
            return false;
        }
    }

    /// <summary>Waits for the end of the other changes, then checks that one on the working tree is possible.</summary>
    /// <returns>What to dispose of at the end of the change.</returns>
    private async Task<IDisposable> BeginChangeAsync(Func<DiskRepository, OperationSupport> check, CancellationToken cancellationToken)
    {
        if (Disk is not { WorkTree: not null } disk)
        {
            throw new GitException("The repository has no working directory.");
        }

        await ChangeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            check(disk).ThrowIfUnsupported();
            return new Change(ChangeLock);
        }
        catch
        {
            ChangeLock.Release();
            throw;
        }
    }

    private sealed class Change(SemaphoreSlim changeLock) : IDisposable
    {
        public void Dispose() => changeLock.Release();
    }
}
