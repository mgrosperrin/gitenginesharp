using System.Buffers.Binary;
using GitEngineSharp.Files;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// A pack of a repository on the disk and its index. They are opened at the first use, and stay open: another program can then delete them
/// without consequence. Several threads can use it.
/// </summary>
/// <param name="path">The path of the pack, without its extension.</param>
/// <param name="algorithm">The hash algorithm of the repository.</param>
/// <param name="limits">What an object may cost.</param>
/// <param name="cache">Keeps the bases that were rebuilt.</param>
internal sealed class DiskPack(string path, GitHashAlgorithm algorithm, PackLimits limits, PackCache cache) : IDisposable
{
    private readonly Lock _lock = new();
    private volatile Content? _content;

    /// <summary>Whether the pack was deleted before it was opened. Its objects are now elsewhere.</summary>
    public bool IsDeleted { get; private set; }

    /// <summary>What prevents the use of the pack, or null.</summary>
    public GitInvalidDataException? Error { get; private set; }

    /// <summary>Finds an object, or returns null if it is not there or if the pack cannot be used.</summary>
    /// <exception cref="GitInvalidDataException">The index is corrupted.</exception>
    public (PackReader Reader, long Offset)? Find(ObjectId id) =>
        Open() is { } content && content.Index.FindOffset(id) is { } offset ? (content.Reader, offset) : null;

    /// <summary>Shows that the objects of the pack are still useful, so that "git gc" keeps them.</summary>
    /// <returns>Whether this was possible.</returns>
    public bool Refresh()
    {
        try
        {
            File.SetLastWriteTimeUtc(path + ".pack", DateTime.UtcNow);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_content is { } content)
            {
                cache.Remove(content.Storage);
                content.Dispose();
                _content = null;
            }

            IsDeleted = true;
        }
    }

    private Content? Open()
    {
        if (_content is { } known)
        {
            return known;
        }

        lock (_lock)
        {
            if (_content is null && !IsDeleted && Error is null)
            {
                try
                {
                    _content = FileRetry.Run(() => new Content(path, algorithm, limits, cache));
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    IsDeleted = true;
                }
                catch (GitInvalidDataException e)
                {
                    Error = e;
                }
                catch (UnauthorizedAccessException e) when (OperatingSystem.IsWindows())
                {
                    // Windows also says so for a file that was deleted but that another program still uses: the object can be elsewhere.
                    Error = new GitInvalidDataException($"The pack '{path}' cannot be read: {e.Message}", e);
                }
            }

            return _content;
        }
    }

    private sealed class Content : IDisposable
    {
        public Content(string path, GitHashAlgorithm algorithm, PackLimits limits, PackCache cache)
        {
            Index = new PackIndex(path + ".idx", algorithm);
            try
            {
                Storage = FilePackStorage.Open(path + ".pack");
                Check(path, algorithm);
            }
            catch
            {
                Storage?.Dispose();
                Index.Dispose();
                throw;
            }

            Reader = new PackReader(Storage, algorithm, Index.FindOffset, limits, cache);
        }

        public PackIndex Index { get; }

        public FilePackStorage Storage { get; }

        public PackReader Reader { get; }

        public void Dispose()
        {
            Reader.Dispose();
            Storage.Dispose();
            Index.Dispose();
        }

        /// <summary>
        /// Checks that the two files go together. Another program can have replaced them, since the name of a pack does not always change with
        /// its content.
        /// </summary>
        private void Check(string path, GitHashAlgorithm algorithm)
        {
            Span<byte> header = stackalloc byte[PackIndexer.HeaderLength];
            Span<byte> checksum = stackalloc byte[ObjectId.GetByteLength(algorithm)];
            if (Storage.Length < header.Length + checksum.Length
                || Storage.Read(0, header) != header.Length
                || Storage.Read(Storage.Length - checksum.Length, checksum) != checksum.Length
                || !header.StartsWith("PACK"u8)
                || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) is not (2 or 3))
            {
                throw new GitInvalidDataException($"The file '{path}.pack' is not a pack, or its version is unknown.");
            }

            if (BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != Index.Count || new ObjectId(checksum) != Index.PackChecksum)
            {
                throw new GitInvalidDataException($"The pack '{path}.pack' does not match its index.");
            }
        }
    }
}
