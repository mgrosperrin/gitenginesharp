using System.Buffers;
using System.Text;
using GitEngineSharp.Conversion;
using GitEngineSharp.Features;
using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>Stores the content of files in a repository, converted as "git add" does. A file that needs no conversion can have any size.</summary>
/// <param name="repository">The repository, which must have a working tree.</param>
/// <param name="objects">Its objects.</param>
/// <param name="index">The index before the files are added.</param>
/// <param name="files">The files of the working tree.</param>
/// <param name="warn">Receives a text for each thing that Git reports without failing.</param>
internal sealed class FileContentWriter(
    DiskRepository repository, DiskObjectStore objects, StagingIndex index, WorkingTreeFiles files, Action<string> warn)
{
    private const int BufferLength = 64 * 1024;

    /// <summary>A larger file is not held in memory, unless it is converted. It is then read twice: its ID must be known first.</summary>
    private const int MaxMemoryLength = 4 * 1024 * 1024;

    private readonly ContentComparer _conversions = new(repository, objects, index, files);

    /// <summary>Records what prevents a file from being added.</summary>
    /// <param name="path">The path in the index, which gives the attributes.</param>
    /// <param name="source">The path of the file, which is not a symbolic link.</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The attributes of the file are invalid.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public void Check(GitPath path, GitPath source, OperationSupport support)
    {
        var conversion = _conversions.CreateConversion(path);
        var worst = new OperationSupport(repository.Options);
        conversion.CheckAdd(worst, isLfsContent: false);
        if (!worst.IsSupported)
        {
            // Only now, since most files have no filter.
            using var file = Open(source);
            conversion.CheckAdd(support, IsStoredAsIs(file));
        }
    }

    /// <summary>Stores a file or the target of a symbolic link.</summary>
    /// <param name="path">The path in the index.</param>
    /// <param name="source">The path of the file.</param>
    /// <param name="isLink">Whether the file is a symbolic link.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The ID, and whether the file has a filter that the options ignore.</returns>
    /// <exception cref="GitException">The file cannot be converted, or its content is part of a SHA-1 collision attack.</exception>
    /// <exception cref="IOException">The file cannot be read or is being changed, or the object cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read, or the object cannot be written.</exception>
    public async ValueTask<(ObjectId Id, bool HasIgnoredFilter)> WriteAsync(
        GitPath path, GitPath source, bool isLink, CancellationToken cancellationToken)
    {
        if (isLink)
        {
            return (await WriteAsync(ReadTarget(source), cancellationToken).ConfigureAwait(false), false);
        }

        var conversion = _conversions.CreateConversion(path);
        var file = Open(source);
        await using (file.ConfigureAwait(false))
        {
            var hasIgnoredFilter = ContentComparer.HasFilter(conversion, IsStoredAsIs(file));
            if (file.Length > MaxMemoryLength && (!conversion.IsChangedByAdd || IsKeptBinary(conversion, file, cancellationToken)))
            {
                return (await WriteLargeAsync(source, file, cancellationToken).ConfigureAwait(false), hasIgnoredFilter);
            }

            if (file.Length > Array.MaxLength)
            {
                throw new IOException($"The file '{Show(source)}' is too large to be converted.");
            }

            var content = new byte[file.Length];
            var length = await file.ReadAtLeastAsync(content, content.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            var converted = conversion.ToRepository(
                content.AsMemory(0, length), isStored: true, () => FindIndexed(path) is { } id ? objects.Read(id, cancellationToken)?.Content : null, warn);
            return (await WriteAsync(converted, cancellationToken).ConfigureAwait(false), hasIgnoredFilter);
        }
    }

    private static string Show(GitPath path) => UntrustedText.Neutralize(path.ToString());

    private static bool IsStoredAsIs(FileStream file)
    {
        Span<byte> start = stackalloc byte[LfsPointer.MaxLength];
        var read = file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        file.Position = 0;
        return LfsPointer.IsStoredAsIs(start[..read]);
    }

    /// <summary>Whether the content is stored as it is because it is binary. For a text, a warning can still be needed.</summary>
    private static bool IsKeptBinary(FileConversion conversion, FileStream file, CancellationToken cancellationToken)
    {
        if (conversion.TextRule is TextRule.Text or TextRule.TextLf or TextRule.TextCrlf)
        {
            return false;
        }

        var isBinary = false;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferLength);
        try
        {
            var isKept = conversion.IsKeptByAdd(() =>
            {
                var statistics = ContentComparer.Measure(file, buffer, file.Read(buffer), cancellationToken);
                isBinary = statistics.IsBinary;
                return statistics;
            });
            return isKept && isBinary;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            file.Position = 0;
        }
    }

    private FileStream Open(GitPath source) =>
        new(files.GetFullPath(source), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);

    /// <summary>The content that the index has, on our side in a conflict.</summary>
    private ObjectId? FindIndexed(GitPath path) =>
        (index.Find(path) ?? index.Find(path, stage: 2)) is { IsIntentToAdd: false } entry && entry.Mode != GitFileMode.Submodule ? entry.Id : null;

    private byte[] ReadTarget(GitPath source)
    {
        var path = files.GetFullPath(source);
        var target = new FileInfo(path).LinkTarget ?? throw new FileNotFoundException("The symbolic link no longer exists.", path);

        // .NET replaces the bytes that it cannot decode: something else would be stored.
        return target.Contains('\uFFFD', StringComparison.Ordinal)
            ? throw new IOException($"The symbolic link '{Show(source)}' cannot be added: its target is not valid UTF-8.")
            : Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? target.Replace('\\', '/') : target);
    }

    private async ValueTask<ObjectId> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var id = ObjectHeader.ComputeId(GitObjectType.Blob, content.Span, objects.Algorithm);
        await objects.WriteAsync(ObjectSource.FromContent(id, GitObjectType.Blob, content), cancellationToken).ConfigureAwait(false);
        return id;
    }

    private async ValueTask<ObjectId> WriteLargeAsync(GitPath source, FileStream file, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferLength);
        ObjectId id;
        var length = file.Length;
        try
        {
            id = ContentComparer.ComputeId(file, buffer, file.Read(buffer), objects.Algorithm, cancellationToken)
                ?? throw new IOException($"The file '{Show(source)}' is being changed by another program.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        await objects.WriteAsync(ObjectSource.FromStream(id, length, _ => ValueTask.FromResult<Stream>(Open(source))), cancellationToken)
            .ConfigureAwait(false);
        return id;
    }
}
