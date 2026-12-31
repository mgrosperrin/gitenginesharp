using GitEngineSharp.Files;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Staging;

/// <summary>The index of a working tree on the disk.</summary>
internal sealed class IndexFile(string path, GitHashAlgorithm algorithm)
{
    /// <summary>How to write the file.</summary>
    public required IndexSettings Settings { get; init; }

    /// <summary>Gives the index of a repository. Each linked worktree has its own.</summary>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public static IndexFile Create(DiskRepository repository) =>
        new(Path.Join(repository.Location.GitDirectory, "index"), repository.Format.HashAlgorithm)
        {
            Settings = IndexSettings.Read(repository.Configuration),
        };

    /// <summary>Reads the index, which is empty if there is no file.</summary>
    /// <exception cref="GitInvalidDataException">The file is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The index is split or sparse, or requires an unknown extension.</exception>
    public StagingIndex Read(CancellationToken cancellationToken)
    {
        FileStream file;
        try
        {
            // Opening a pipe could wait forever, but its size is zero.
            var info = new FileInfo(path);
            info = info.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? info;
            if (info.Length == 0)
            {
                throw new GitInvalidDataException("The index is empty.");
            }

            file = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (Directory.Exists(path))
            {
                throw new GitInvalidDataException("The index is a directory.", e);
            }

            return new StagingIndex(algorithm);
        }

        using (file)
        {
            if (file.Length > Array.MaxLength)
            {
                throw new GitInvalidDataException("The index is too large.");
            }

            var content = new byte[file.Length];
            file.ReadExactly(content);
            return IndexReader.Read(content, algorithm, File.GetLastWriteTimeUtc(file.SafeFileHandle), cancellationToken);
        }
    }

    /// <summary>
    /// Prevents any other program from changing the index, then reads its current content. A change that is based on an older content must
    /// be made again on this one, unless <see cref="LockedIndex.IsSameAs"/> shows that both are equal.
    /// </summary>
    /// <exception cref="GitLockedException">Another program is changing the index.</exception>
    /// <exception cref="GitInvalidDataException">The file is invalid.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The index is split or sparse, must become so, or requires an unknown extension.</exception>
    public LockedIndex Lock(CancellationToken cancellationToken)
    {
        if (Settings.UnsupportedFeature is var (feature, key))
        {
            throw new GitFeatureNotSupportedException(feature, $"the setting '{key}'");
        }

        var file = new LockFile(path);
        try
        {
            return new LockedIndex(file, Read(cancellationToken), Settings);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
