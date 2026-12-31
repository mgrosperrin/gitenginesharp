using System.Text;
using GitEngineSharp.Files;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>A pack that was received in a temporary file. It is deleted, unless it is added to the repository.</summary>
internal sealed class DiskReceivedPack : IReceivedPack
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

    /// <summary>Whether an object is too large to be read as a whole.</summary>
    /// <param name="ids">The objects to examine.</param>
    /// <param name="maxLength">The largest size.</param>
    public bool HasLargerObject(IEnumerable<ObjectId> ids, long maxLength) => ids.Any(id =>
        PackReader.ReadHeader(_storage, Content.Entries[id].Offset, id.Algorithm).Header is { IsDelta: false } header && header.Length > maxLength);

    /// <summary>Writes the index, then gives all the files their final names. <see cref="Content"/> can no longer be used.</summary>
    /// <param name="isKept">
    /// Whether to protect the pack from "git gc" with a ".keep" file, which the caller must delete once references designate the objects.
    /// </param>
    /// <returns>The path of the ".keep" file, or null if there is none or if it already existed.</returns>
    public string? Install(bool isKept = false)
    {
        if (_entries.Count == 0)
        {
            return null;
        }

        if (_options.Hardening.IncludesPacks)
        {
            _storage.Flush();
        }

        Content.Dispose();
        _storage.Dispose();
        var index = Path.Join(_directory, $"tmp_idx_{Guid.NewGuid():N}");
        var reverseIndex = Path.Join(_directory, $"tmp_rev_{Guid.NewGuid():N}");
        string? keepPath = null;
        var isInstalled = false;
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
            keepPath = isKept ? CreateKeepFile(path + ".keep") : null;
            ReadOnlyFile.Install(_path, path + ".pack");
            if (_options.WritesReverseIndex)
            {
                ReadOnlyFile.Install(reverseIndex, path + ".rev");
            }

            ReadOnlyFile.Install(index, path + ".idx");
            isInstalled = true;
            return keepPath;
        }
        finally
        {
            if (!isInstalled && keepPath is not null)
            {
                File.Delete(keepPath);
            }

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

    /// <returns>The path, or null if the file already exists: someone else decides when to delete it.</returns>
    private static string? CreateKeepFile(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            file.Write(Encoding.UTF8.GetBytes($"fetch {Environment.ProcessId}\n"));
            return path;
        }
        catch (IOException) when (File.Exists(path))
        {
            return null;
        }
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
