using GitEngineSharp.Files;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.References;

/// <summary>Reads the file "packed-refs", again only if it has changed.</summary>
internal sealed class PackedReferenceFile(RepositoryLocation location, GitHashAlgorithm algorithm)
{
    private const int MaxLength = 512 * 1024 * 1024;

    /// <summary>The least precise file systems store dates to two seconds.</summary>
    private static readonly TimeSpan DatePrecision = TimeSpan.FromSeconds(2);

    private volatile Snapshot? _snapshot;

    /// <summary>The path of the file. If it is a link, its target is used, as in Git.</summary>
    public string GetPath() =>
        Path.Join(location.CommonDirectory, "packed-refs") is var path && new FileInfo(path).LinkTarget is null ? path : RealPath.Resolve(path);

    /// <summary>Gives the current content.</summary>
    /// <param name="usesCache">
    /// Whether an unchanged length and date are enough to use what was already read. They are not before writing the file again, since a
    /// reference would be lost if they were wrong.
    /// </param>
    /// <exception cref="GitInvalidDataException">The file is invalid.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public PackedReferences Read(bool usesCache = true)
    {
        var path = GetPath();
        try
        {
            var file = new FileInfo(path);
            if (usesCache && _snapshot is { IsReliable: true } snapshot && snapshot.Length == file.Length && snapshot.Date == file.LastWriteTimeUtc)
            {
                return snapshot.Content;
            }

            FileOwner.ThrowIfNotOrdinaryFile(path);
            return ReadAgain(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new PackedReferences(default, algorithm);
        }
    }

    private PackedReferences ReadAgain(string path)
    {
        var now = DateTime.UtcNow;
        using var file = FileRetry.Run(() => File.OpenHandle(path, share: FileShare.ReadWrite | FileShare.Delete));
        var date = File.GetLastWriteTimeUtc(file);
        var length = RandomAccess.GetLength(file);
        if (length > MaxLength)
        {
            throw new GitInvalidDataException($"The file '{path}' is too large.");
        }

        // The file is never changed, but replaced: its length is final.
        var content = new byte[length];
        for (var read = 0; read < content.Length;)
        {
            var count = RandomAccess.Read(file, content.AsSpan(read), read);
            read += count > 0 ? count : throw new GitInvalidDataException($"The file '{path}' was truncated while it was being read.");
        }

        // A file that has just been written could be replaced by another one that has the same date and the same length.
        var result = new PackedReferences(content, algorithm);
        _snapshot = new Snapshot(result, length, date, IsReliable: now - date > DatePrecision);
        return result;
    }

    private sealed record Snapshot(PackedReferences Content, long Length, DateTime Date, bool IsReliable);
}
