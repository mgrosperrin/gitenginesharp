using System.Buffers;
using System.IO.Compression;
using GitEngineSharp.Files;
using GitEngineSharp.Hashing;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The objects that have their own file in the "objects" directory of a repository. Several threads and programs can use it at the same
/// time: a file only appears once it is complete, and never changes.
/// </summary>
internal sealed class LooseObjectStore(string directory, GitHashAlgorithm algorithm)
{
    private const int BufferLength = 32 * 1024;
    private const int MaxAttempts = 100;

    // As in Git, no one can change the file.
    private const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>How new files are written.</summary>
    public required LooseObjectOptions Options { get; init; }

    /// <summary>Whether an object has its own file.</summary>
    public bool Contains(ObjectId id) => File.Exists(GetPath(id));

    /// <summary>The type and the size of an object, or null if it does not have its own file.</summary>
    /// <exception cref="GitInvalidDataException">The file is corrupted.</exception>
    public (GitObjectType Type, long Length)? ReadHeader(ObjectId id)
    {
        using var file = Open(id);
        if (file is null)
        {
            return null;
        }

        using var reader = new LooseObjectReader(file, id);
        return ReadHeader(reader, stackalloc byte[ObjectHeader.MaxLength], out _, out _);
    }

    /// <summary>Reads an object, or returns null if it does not have its own file. Whether the content matches the ID is not checked.</summary>
    /// <exception cref="GitInvalidDataException">The file is corrupted, or the object exceeds the limit.</exception>
    public PackObject? Read(ObjectId id, long maxLength, CancellationToken cancellationToken)
    {
        using var file = Open(id);
        if (file is null)
        {
            return null;
        }

        using var reader = new LooseObjectReader(file, id);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferLength);
        try
        {
            var (type, length) = ReadHeader(reader, buffer, out var headerLength, out var available);
            if (length > Math.Min(maxLength, Array.MaxLength))
            {
                throw new GitInvalidDataException($"The object {id} has {length} bytes, more than the limit of {maxLength}.");
            }

            // The size is only believed as far as the data confirm it.
            var start = buffer.AsSpan(headerLength, available - headerLength);
            var content = new byte[Math.Min(length, BufferLength)];
            var total = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (start.Length > length - total)
                {
                    throw reader.CreateCorrupted();
                }

                if (start.Length > content.Length - total)
                {
                    Array.Resize(ref content, (int)Math.Min(length, Math.Max(total + start.Length, content.Length * 2L)));
                }

                start.CopyTo(content.AsSpan(total));
                total += start.Length;
                var read = reader.Read(buffer);
                if (read == 0)
                {
                    break;
                }

                start = buffer.AsSpan(0, read);
            }

            return total == length ? new PackObject(type, content) : throw reader.CreateCorrupted();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Shows that an object is still useful: "git gc" deletes the unused objects whose file is old, even if a program is about to use them.
    /// </summary>
    /// <returns>Whether the object has its own file and it could be marked.</returns>
    public bool Refresh(ObjectId id)
    {
        try
        {
            File.SetLastWriteTimeUtc(GetPath(id), DateTime.UtcNow);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Writes an object, unless it already has its own file.</summary>
    /// <exception cref="IOException">The file cannot be written, or the content is no longer the one that was added.</exception>
    public async ValueTask WriteAsync(ObjectSource source, CancellationToken cancellationToken)
    {
        if (source.Id.Algorithm != algorithm)
        {
            throw new ArgumentException("The object uses another hash algorithm than the repository.", nameof(source));
        }

        if (Refresh(source.Id))
        {
            return;
        }

        var path = GetPath(source.Id);
        var parent = Path.GetDirectoryName(path)!;

        // "git gc" deletes the old files that have this prefix.
        var temporary = Path.Join(parent, $"tmp_obj_{Guid.NewGuid():N}");
        try
        {
            var file = CreateFile(temporary, parent);
            await using (file.ConfigureAwait(false))
            {
                await WriteFileAsync(file, source, cancellationToken).ConfigureAwait(false);
            }

            Options.Permissions?.Apply(temporary);
            Install(temporary, path);
        }
        finally
        {
            Delete(temporary);
        }
    }

    private static void Install(string temporary, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(temporary, FileAttributes.ReadOnly);
        }

        try
        {
            File.Move(temporary, path, overwrite: false);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another thread or program has just written the same object.
        }
    }

    private static void Delete(string temporary)
    {
        if (File.Exists(temporary))
        {
            File.SetAttributes(temporary, FileAttributes.Normal);
            File.Delete(temporary);
        }
    }

    private static (GitObjectType Type, long Length) ReadHeader(LooseObjectReader reader, Span<byte> buffer, out int headerLength, out int available)
    {
        available = 0;
        while (true)
        {
            var read = available < buffer.Length ? reader.Read(buffer[available..]) : 0;
            available += read;
            headerLength = buffer[..Math.Min(available, ObjectHeader.MaxLength)].IndexOf((byte)0) + 1;
            if (headerLength > 0)
            {
                return ObjectHeader.Read(buffer[..(headerLength - 1)]) ?? throw reader.CreateCorrupted();
            }

            if (read == 0 || available >= ObjectHeader.MaxLength)
            {
                throw reader.CreateCorrupted();
            }
        }
    }

    private static IOException CreateChanged(ObjectSource source) => new($"The content of the object {source.Id} changed after it was added.");

    private FileStream CreateFile(string path, string parent)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = Mode;
        }

        for (var i = 1; ; i++)
        {
            try
            {
                if (!Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                    Options.Permissions?.Apply(parent);
                }

                return new FileStream(path, options);
            }
            catch (Exception e) when (i < MaxAttempts && IsDeletion(e))
            {
                // "git gc" has just deleted the directory because it was empty.
            }
        }
    }

    /// <summary>
    /// Whether a directory does not exist any longer. While it is being deleted, Windows refuses access to it, and macOS can say that the
    /// path is invalid.
    /// </summary>
    private static bool IsDeletion(Exception error)
    {
        const int InvalidArgument = 22;
        if (OperatingSystem.IsMacOS() && error is IOException { HResult: InvalidArgument })
        {
            return true;
        }

        if (OperatingSystem.IsWindows() && error is UnauthorizedAccessException)
        {
            Thread.Sleep(1);
            return true;
        }

        return error is DirectoryNotFoundException or FileNotFoundException;
    }

    private async ValueTask WriteFileAsync(FileStream file, ObjectSource source, CancellationToken cancellationToken)
    {
        var stream = new ZLibStream(file, new ZLibCompressionOptions { CompressionLevel = Options.CompressionLevel }, leaveOpen: true);
        await using (stream.ConfigureAwait(false))
        {
            await WriteContentAsync(stream, source, cancellationToken).ConfigureAwait(false);
        }

        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (Options.IsHardened)
        {
            file.Flush(flushToDisk: true);
        }
    }

    private async ValueTask WriteContentAsync(ZLibStream stream, ObjectSource source, CancellationToken cancellationToken)
    {
        // The content was read a first time to compute its ID. It could have changed since.
        using var hash = FastHash.Create(algorithm);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferLength);
        try
        {
            var headerLength = ObjectHeader.Write(buffer, source.Type, source.Length);
            hash.AppendData(buffer, 0, headerLength);
            await stream.WriteAsync(buffer.AsMemory(0, headerLength), cancellationToken).ConfigureAwait(false);
            if (source.Memory is { } memory)
            {
                hash.AppendData(memory.Span);
                await stream.WriteAsync(memory, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await CopyAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (FastHash.Finish(hash) != source.Id)
        {
            throw CreateChanged(source);
        }

        async ValueTask CopyAsync()
        {
            var content = await source.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (content.ConfigureAwait(false))
            {
                var remaining = source.Length;
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    remaining -= read;
                    if (remaining < 0)
                    {
                        throw CreateChanged(source);
                    }

                    hash.AppendData(buffer, 0, read);
                    await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private FileStream? Open(ObjectId id)
    {
        try
        {
            return new FileStream(GetPath(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private string GetPath(ObjectId id)
    {
        var text = id.ToString();
        return Path.Join(directory, text[..2], text[2..]);
    }
}
