using System.Buffers;
using System.Text;
using GitEngineSharp.Attributes;
using GitEngineSharp.Conversion;
using GitEngineSharp.Features;
using GitEngineSharp.Hashing;
using GitEngineSharp.Objects;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.WorkingTree;

/// <summary>
/// Tells whether adding a file would store the content that its entry already has: line endings and encodings are converted as "git add"
/// does. Several threads can use it, for a single operation: the attributes are read once.
/// </summary>
internal sealed class ContentComparer
{
    private const int BufferLength = 64 * 1024;

    private readonly DiskRepository _repository;
    private readonly IObjectStore _objects;
    private readonly StagingIndex _index;
    private readonly WorkingTreeFiles _files;
    private readonly ConversionSettings _settings;
    private readonly AttributeReader _attributes;
    private readonly Lock _attributesLock = new();

    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public ContentComparer(DiskRepository repository, IObjectStore objects, StagingIndex index, WorkingTreeFiles files)
    {
        (_repository, _objects, _index, _files) = (repository, objects, index, files);
        _settings = ConversionSettings.Read(repository.Configuration);

        // As in Git, a file of attributes that is unusable is ignored.
        var sources = AttributeSources.Load(
            repository.Configuration.Sources, repository.Configuration, repository.Location.CommonDirectory, repository.WorkTree);
        _attributes = new AttributeReader(ReadAttributes, sources, repository.Configuration.GetBoolean("core.ignoreCase") ?? false);
    }

    /// <summary>Compares a file or a symbolic link with its entry.</summary>
    /// <param name="entry">The entry, whose mode was already compared.</param>
    /// <param name="file">The state of the file.</param>
    /// <param name="isResized">Whether the file no longer has the size that it had when it was last the same as its entry.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="FileNotFoundException">The file no longer exists.</exception>
    /// <exception cref="DirectoryNotFoundException">Its directory no longer exists.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    /// <exception cref="GitFeatureNotSupportedException">The file needs a filter or an encoding that is not supported.</exception>
    /// <exception cref="GitException">The attributes of the file are invalid, or the content is part of a SHA-1 collision attack.</exception>
    public ContentComparison Compare(IndexEntry entry, FileState file, bool isResized, CancellationToken cancellationToken)
    {
        var path = _files.GetFullPath(entry.Path);
        if (file.Mode == GitFileMode.SymbolicLink)
        {
            return IsSameLink(entry, path, cancellationToken) ? ContentComparison.Same : ContentComparison.Different;
        }

        if (file.Stamp.Size == 0 && SpecialFile.IsSpecial(path))
        {
            return ContentComparison.Different;
        }

        var conversion = CreateConversion(entry.Path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferLength);
        try
        {
            var read = stream.ReadAtLeast(buffer, LfsPointer.MaxLength, throwOnEndOfStream: false);
            var isStoredAsIs = LfsPointer.IsStoredAsIs(buffer.AsSpan(0, read));
            var support = new OperationSupport(_repository.Options);
            conversion.CheckAdd(support, isStoredAsIs);
            support.ThrowIfUnsupported();

            // The pointer that replaces a large file has another size, but is what Git stores.
            var isChanged = conversion.IsChangedByAdd;
            if (!isChanged && isResized && !isStoredAsIs)
            {
                return ContentComparison.Different;
            }

            if (isChanged && conversion.IsKeptByAdd(() => Measure(stream, buffer, read, cancellationToken)))
            {
                isChanged = false;
                stream.Position = 0;
                read = stream.Read(buffer);
            }

            var id = isChanged
                ? ComputeConverted(entry, conversion, stream, cancellationToken)
                : ComputeId(stream, buffer, read, entry.Id.Algorithm, cancellationToken);
            return id != entry.Id ? ContentComparison.Different
                : HasFilter(conversion, isStoredAsIs) ? ContentComparison.SameWithoutFilter
                : ContentComparison.Same;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Whether the file has a filter that is not supported, even if the options ignore it.</summary>
    public static bool HasFilter(FileConversion conversion, bool isStoredAsIs)
    {
        var support = new OperationSupport(new GitRepositoryOptions());
        conversion.CheckAdd(support, isStoredAsIs);
        return !support.IsSupported;
    }

    /// <summary>Counts what tells whether a file is a text. The rest is not read once it would change nothing.</summary>
    public static TextStatistics Measure(FileStream stream, byte[] buffer, int read, CancellationToken cancellationToken)
    {
        var counter = new TextCounter();
        while (read > 0 && !counter.IsDecided)
        {
            cancellationToken.ThrowIfCancellationRequested();
            counter.Append(buffer.AsSpan(0, read));
            read = stream.Read(buffer);
        }

        return counter.Finish();
    }

    /// <summary>Computes the ID of a file as it is.</summary>
    /// <returns>The ID, or null if the file is being changed.</returns>
    public static ObjectId? ComputeId(FileStream stream, byte[] buffer, int read, GitHashAlgorithm algorithm, CancellationToken cancellationToken)
    {
        var length = stream.Length;
        Span<byte> header = stackalloc byte[ObjectHeader.MaxLength];
        using var hasher = new ObjectHasher(algorithm);
        hasher.Append(header[..ObjectHeader.Write(header, GitObjectType.Blob, length)]);
        var remaining = length;
        while (read > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            remaining -= read;
            if (remaining < 0)
            {
                return null;
            }

            hasher.Append(buffer.AsSpan(0, read));
            read = stream.Read(buffer);
        }

        return remaining == 0 ? hasher.Finish() : null;
    }

    private ObjectId ComputeConverted(IndexEntry entry, FileConversion conversion, FileStream stream, CancellationToken cancellationToken)
    {
        if (stream.Length > Array.MaxLength)
        {
            throw new IOException($"The file '{UntrustedText.Neutralize(entry.Path.ToString())}' is too large to be converted.");
        }

        var content = new byte[stream.Length];
        var length = 0;
        int read;
        stream.Position = 0;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            read = stream.Read(content, length, Math.Min(BufferLength, content.Length - length));
            length += read;
        }
        while (read > 0);

        // As in Git, a content that is invalid in its encoding is compared as it is.
        var converted = conversion.ToRepository(
            content.AsMemory(0, length), isStored: false, () => _objects.Read(entry.Id, cancellationToken)?.Content, _ => { });
        return ObjectHeader.ComputeId(GitObjectType.Blob, converted.Span, entry.Id.Algorithm);
    }

    private bool IsSameLink(IndexEntry entry, string path, CancellationToken cancellationToken)
    {
        var target = new FileInfo(path).LinkTarget ?? throw new FileNotFoundException("The symbolic link no longer exists.", path);
        target = OperatingSystem.IsWindows() ? target.Replace('\\', '/') : target;
        if (ObjectHeader.ComputeId(GitObjectType.Blob, Encoding.UTF8.GetBytes(target), entry.Id.Algorithm) == entry.Id)
        {
            return true;
        }

        // .NET replaces the bytes that it cannot decode. The target can only be the expected one if both give the same text.
        if (target.Contains('\uFFFD', StringComparison.Ordinal)
            && _objects.Read(entry.Id, cancellationToken) is { } expected
            && Encoding.UTF8.GetString(expected.Content.Span) == target)
        {
            throw new IOException($"The target of the symbolic link '{UntrustedText.Neutralize(path)}' cannot be compared: it is not valid UTF-8.");
        }

        return false;
    }

    /// <summary>Tells how a file is converted.</summary>
    /// <exception cref="GitInvalidDataException">The attributes of the file are invalid.</exception>
    public FileConversion CreateConversion(GitPath path)
    {
        AttributeSet attributes;
        lock (_attributesLock)
        {
            attributes = _attributes.Get(path);
        }

        return new FileConversion(path, attributes, _repository.Configuration, _settings, _repository.Options);
    }

    /// <summary>Reads a ".gitattributes" file or, if it is not in the working tree, what the index has for it.</summary>
    private AttributeContent? ReadAttributes(GitPath path)
    {
        if (_files.Read(path) is not null && AttributeSources.ReadFile(_files.GetFullPath(path), followsLinks: false) is { } content)
        {
            return content;
        }

        // In a conflict, our side.
        return (_index.Find(path) ?? _index.Find(path, stage: 2)) is { Mode: GitFileMode.File or GitFileMode.Executable, IsIntentToAdd: false } entry
            && _objects.Read(entry.Id, CancellationToken.None) is { Type: GitObjectType.Blob } blob
            ? new AttributeContent(blob.Content, IsObject: true)
            : null;
    }
}
