using GitEngineSharp.Files;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>A pack that was received in a temporary file. It is deleted, unless it is added to the repository.</summary>
internal sealed class DiskReceivedPack : IDisposable
{
    private readonly string _directory;
    private readonly string _path;
    private readonly FilePackStorage _storage;
    private readonly IReadOnlyList<PackEntry> _entries;
    private readonly ObjectId _checksum;
    private readonly DiskObjectOptions _options;

    /// <param name="directory">The directory of the packs.</param>
    /// <param name="path">The temporary file.</param>
    /// <param name="storage">The same file, which this object closes.</param>
    /// <param name="entries">Its objects.</param>
    /// <param name="checksum">Its checksum.</param>
    /// <param name="options">How to write files.</param>
    /// <param name="content">Gives access to the objects. Closed by this object.</param>
    public DiskReceivedPack(
        string directory,
        string path,
        FilePackStorage storage,
        IReadOnlyList<PackEntry> entries,
        ObjectId checksum,
        DiskObjectOptions options,
        ReceivedPack content)
    {
        (_directory, _path, _storage, _entries, _checksum, _options, Content) = (directory, path, storage, entries, checksum, options, content);
    }

    /// <summary>The objects.</summary>
    public ReceivedPack Content { get; }

    /// <summary>Writes the index, then gives all the files their final names. <see cref="Content"/> can no longer be used.</summary>
    public void Install()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        if (_options.Hardening.IncludesPacks)
        {
            _storage.Flush();
        }

        Content.Dispose();
        _storage.Dispose();
        var index = Path.Join(_directory, $"tmp_idx_{Guid.NewGuid():N}");
        var reverseIndex = Path.Join(_directory, $"tmp_rev_{Guid.NewGuid():N}");
        try
        {
            Write(index, stream => PackIndexWriter.WriteIndex(stream, _entries, _checksum));
            if (_options.WritesReverseIndex)
            {
                Write(reverseIndex, stream => PackIndexWriter.WriteReverseIndex(stream, _entries, _checksum));
            }

            // A pack only exists for other programs once it has an index: it comes last.
            var path = Path.Join(_directory, $"pack-{_checksum}");
            _options.Loose.Permissions?.Apply(_path);
            ReadOnlyFile.Install(_path, path + ".pack");
            if (_options.WritesReverseIndex)
            {
                ReadOnlyFile.Install(reverseIndex, path + ".rev");
            }

            ReadOnlyFile.Install(index, path + ".idx");
        }
        finally
        {
            ReadOnlyFile.Delete(index);
            ReadOnlyFile.Delete(reverseIndex);
        }
    }

    public void Dispose()
    {
        Content.Dispose();
        _storage.Dispose();
        ReadOnlyFile.Delete(_path);
    }

    private void Write(string path, Action<Stream> write)
    {
        using (var file = ReadOnlyFile.Create(path))
        {
            write(file);
            if (_options.Hardening.IncludesPackIndexes)
            {
                file.Flush(flushToDisk: true);
            }
        }

        _options.Loose.Permissions?.Apply(path);
    }
}
