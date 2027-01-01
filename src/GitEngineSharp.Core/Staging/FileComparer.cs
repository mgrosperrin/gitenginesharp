namespace GitEngineSharp.Staging;

/// <summary>Compares the entries of the index with files, without reading their content.</summary>
/// <remarks>
/// The properties that .NET does not give are not compared: see <see cref="FileStamp"/>. On Unix, a change is therefore missed if it keeps
/// the size and restores the modification time, as it is by Git if "core.trustCtime" is false.
/// </remarks>
internal sealed class FileComparer
{
    private readonly bool _trustsChangeTime;
    private readonly bool _trustsExecutableBit;
    private readonly bool _hasSymbolicLinks;

    /// <summary>Reads the settings of a repository.</summary>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public FileComparer(GitConfiguration configuration)
    {
        const string Key = "core.checkStat";
        var isMinimal = configuration.GetString(Key)?.ToUpperInvariant() switch
        {
            null or "DEFAULT" => false,
            "MINIMAL" => true,
            _ => throw new GitInvalidDataException($"The value of '{Key}' is neither 'default' nor 'minimal'."),
        };
        _trustsChangeTime = OperatingSystem.IsWindows() && !isMinimal && (configuration.GetBoolean("core.trustCtime") ?? true);
        _trustsExecutableBit = !OperatingSystem.IsWindows() && (configuration.GetBoolean("core.fileMode") ?? true);
        _hasSymbolicLinks = configuration.GetBoolean("core.symlinks") ?? true;
    }

    /// <summary>Compares an entry with the file at its path.</summary>
    /// <param name="index">The index that contains the entry.</param>
    /// <param name="entry">The entry. For a submodule, only the existence of the directory is checked.</param>
    /// <param name="file">The file.</param>
    public FileComparison Compare(StagingIndex index, IndexEntry entry, FileState file)
    {
        // The user has asked not to look at the file.
        if (entry.IsSkippedInWorkTree || entry.IsAssumedValid)
        {
            return FileComparison.Same;
        }

        if (entry.IsIntentToAdd || !HasSameMode(entry.Mode, file.Mode))
        {
            return FileComparison.Different;
        }

        if (entry.Mode == GitFileMode.Submodule)
        {
            return FileComparison.Unknown;
        }

        var (known, current) = (entry.Stamp, file.Stamp);
        if (known.Size != current.Size)
        {
            // A link is never empty: its size is unknown.
            var isUnknown = known.Size == 0 || (current.Size == 0 && file.Mode == GitFileMode.SymbolicLink);
            return isUnknown ? FileComparison.Unknown : FileComparison.DifferentSize;
        }

        // Without a size, the entry was not compared with the file, unless the content is really empty.
        var isSame = (known.Size != 0 || entry.Id == GetEmptyBlob(entry.Id.Algorithm))
            && known.ModificationSeconds == current.ModificationSeconds
            && HasSameFraction(known.ModificationNanoseconds, current.ModificationNanoseconds)
            && (!_trustsChangeTime || known.ChangeSeconds == current.ChangeSeconds)
            && !index.IsRacy(entry);
        return isSame ? FileComparison.Same : FileComparison.Unknown;
    }

    /// <summary>Gives the mode that "git add" would store for a file: that of its entry if the file system cannot tell.</summary>
    /// <param name="known">The mode of the entry, or none if there is no entry.</param>
    /// <param name="actual">The mode of the file.</param>
    public GitFileMode GetStoredMode(GitFileMode known, GitFileMode actual)
    {
        if (actual is not (GitFileMode.File or GitFileMode.Executable) || (known != GitFileMode.SymbolicLink && _trustsExecutableBit))
        {
            return actual;
        }

        return known switch
        {
            GitFileMode.SymbolicLink when !_hasSymbolicLinks => known,
            GitFileMode.File or GitFileMode.Executable => known,
            _ => _trustsExecutableBit ? actual : GitFileMode.File,
        };
    }

    /// <summary>
    /// Compares what follows the seconds, with the precision of .NET. Git can see through other properties, such as the inode, that a file was
    /// replaced during the second in which it was added. It then relies on them, and nothing else would show the change here.
    /// </summary>
    /// <param name="known">The nanoseconds of the index, or zero if the program that wrote it does not store them.</param>
    /// <param name="current">The nanoseconds of the file.</param>
    private static bool HasSameFraction(uint known, uint current) =>
        known == 0 || known / TimeSpan.NanosecondsPerTick == current / TimeSpan.NanosecondsPerTick;

    private static ObjectId GetEmptyBlob(GitHashAlgorithm algorithm) => algorithm == GitHashAlgorithm.Sha1 ? EmptyBlobs.Sha1 : EmptyBlobs.Sha256;

    private bool HasSameMode(GitFileMode expected, GitFileMode actual) => expected switch
    {
        GitFileMode.File or GitFileMode.Executable =>
            actual == expected || (!_trustsExecutableBit && actual is GitFileMode.File or GitFileMode.Executable),

        // Without symbolic links, a file contains the target.
        GitFileMode.SymbolicLink => actual == expected || (!_hasSymbolicLinks && actual is GitFileMode.File or GitFileMode.Executable),
        GitFileMode.Submodule => actual == GitFileMode.Directory,
        _ => false,
    };

    private static class EmptyBlobs
    {
        public static readonly ObjectId Sha1 = Objects.ObjectHeader.ComputeId(GitObjectType.Blob, [], GitHashAlgorithm.Sha1);
        public static readonly ObjectId Sha256 = Objects.ObjectHeader.ComputeId(GitObjectType.Blob, [], GitHashAlgorithm.Sha256);
    }
}
