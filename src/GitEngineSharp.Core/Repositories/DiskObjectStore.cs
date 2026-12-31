using System.IO.Pipelines;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Objects;
using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The objects of a repository on the disk, including those that it borrows from others. Several threads can use it, and other programs can
/// change the repository at the same time.
/// </summary>
internal sealed class DiskObjectStore : IRepositoryObjects
{
    /// <summary>As in Git by default.</summary>
    private const long CacheLength = 96 * 1024 * 1024;

    private const int MaxAttempts = 5;

    private const int MaxShallowLength = 256 * 1024 * 1024;

    private readonly PackCache _cache = new(CacheLength);
    private readonly DiskObjectOptions _options;
    private readonly PackLimits _limits;
    private readonly string _packDirectory;
    private readonly string _shallowPath;

    // The first one is that of the repository: only this one is changed.
    private readonly (PackDirectory Packs, LooseObjectStore Loose)[] _places;
    private volatile ShallowState? _shallow;

    /// <param name="directory">The directory of the repository, shared by its worktrees.</param>
    /// <param name="algorithm">The hash algorithm of the repository.</param>
    /// <param name="options">How to read and write.</param>
    /// <param name="limits">What an object may cost.</param>
    public DiskObjectStore(string directory, GitHashAlgorithm algorithm, DiskObjectOptions options, PackLimits limits)
    {
        (Algorithm, _options, _limits) = (algorithm, options, limits);
        _shallowPath = Path.Join(directory, "shallow");
        var objects = Path.Join(directory, "objects");
        _packDirectory = Path.Join(objects, "pack");
        _places =
        [
            .. Alternates.Find(objects).Prepend(objects).Select(place => (
                new PackDirectory(Path.Join(place, "pack"), algorithm, options.UsesMultiPackIndex, limits, _cache),
                new LooseObjectStore(place, algorithm) { Options = options.Loose })),
        ];
    }

    public GitHashAlgorithm Algorithm { get; }

    public IReadOnlySet<ObjectId> Shallow
    {
        get
        {
            var file = new FileInfo(_shallowPath);
            var (length, time) = file.Exists ? (file.Length, file.LastWriteTimeUtc) : default;
            if (_shallow is not { } state || state.Length != length || state.Time != time)
            {
                state = new ShallowState(ReadShallow(), length, time);
                _shallow = state;
            }

            return state.Ids;
        }
    }

    public bool IsComplete => false;

    public GitObjectType? FindType(ObjectId id) =>
        Find<GitObjectType?>(id, (reader, offset) => reader.ReadType(offset), loose => loose.ReadHeader(id)?.Type);

    public long? FindLength(ObjectId id) =>
        Find<long?>(id, (reader, offset) => reader.ReadLength(offset), loose => loose.ReadHeader(id)?.Length);

    public PackObject? Read(ObjectId id, CancellationToken cancellationToken) => Find<PackObject?>(
        id, (reader, offset) => reader.Read(offset, cancellationToken), loose => loose.Read(id, _limits.MaxContentLength, cancellationToken));

    /// <summary>Writes an object in its own file, unless it is already there.</summary>
    /// <exception cref="IOException">The file cannot be written, or the content is no longer the one that was added.</exception>
    public async ValueTask WriteAsync(ObjectSource source, CancellationToken cancellationToken)
    {
        if (!Refresh(source.Id))
        {
            await _places[0].Loose.WriteAsync(source, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Receives a pack, without making its objects available yet.</summary>
    /// <param name="input">The pack.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The pack. It must be given to <see cref="Add"/> or disposed of.</returns>
    /// <exception cref="GitInvalidDataException">The pack is malformed or incomplete, or exceeds a limit.</exception>
    public ValueTask<DiskReceivedPack> ReceiveAsync(PipeReader input, CancellationToken cancellationToken) =>
        ReceiveAsync(input, _limits, (id, token) => ValueTask.FromResult(Read(id, token)), cancellationToken);

    async ValueTask<IReceivedPack> IRepositoryObjects.ReceiveAsync(
        PipeReader input, long maxLength, ExternalObjectReader findBase, CancellationToken cancellationToken) =>
        await ReceiveAsync(input, _limits with { MaxPackLength = maxLength }, findBase, cancellationToken).ConfigureAwait(false);

    private async ValueTask<DiskReceivedPack> ReceiveAsync(
        PipeReader input, PackLimits limits, ExternalObjectReader findBase, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_packDirectory))
        {
            Directory.CreateDirectory(_packDirectory);
            _options.Loose.Permissions?.Apply(_packDirectory);
        }

        // "git gc" deletes the old files that have this prefix.
        var path = Path.Join(_packDirectory, $"tmp_pack_{Guid.NewGuid():N}");
        var storage = FilePackStorage.Create(path);
        try
        {
            var (entries, checksum) = await PackIndexer.ReadAsync(input, storage, Algorithm, findBase, limits, cancellationToken).ConfigureAwait(false);
            var content = new ReceivedPack(storage, Algorithm, entries, _limits, _cache);
            return new DiskReceivedPack(_packDirectory, path, storage, entries, checksum, _options, content);
        }
        catch
        {
            storage.Dispose();
            Files.ReadOnlyFile.Delete(path);
            throw;
        }
    }

    /// <summary>Makes the objects of a received pack available, for other programs too.</summary>
    public string? Add(DiskReceivedPack pack, bool isKept = false)
    {
        var keepPath = pack.Install(isKept);
        _places[0].Packs.Refresh(null);
        return keepPath;
    }

    public async ValueTask<IObjectAddition> AddAsync(NewObjects objects, CancellationToken cancellationToken)
    {
        var addition = new DiskObjectAddition(_shallowPath, _options.Loose.Permissions);
        try
        {
            if (!objects.NewShallow.SetEquals(objects.OldShallow))
            {
                addition.LockShallow(objects.OldShallow, objects.NewShallow, ReadShallow, cancellationToken);
            }

            foreach (var (pack, needed) in objects.Packs)
            {
                using var received = (DiskReceivedPack)pack;
                if (objects.KeepsPacks
                    || received.Content.Entries.Keys.Count(id => FindType(id) is null) >= _options.UnpackLimit
                    || received.HasLargerObject(needed, _limits.MaxContentLength))
                {
                    if (Add(received, isKept: true) is { } keepPath)
                    {
                        addition.AddKeepFile(keepPath);
                    }

                    continue;
                }

                // In this order, what an object needs is most often there before it.
                foreach (var entry in received.Content.Entries.Values.Where(e => needed.Contains(e.Id)).OrderByDescending(e => e.Offset))
                {
                    var (type, content) = received.Content.Reader.Read(entry.Offset, cancellationToken);
                    await WriteAsync(ObjectSource.FromContent(entry.Id, type, content), cancellationToken).ConfigureAwait(false);
                }
            }

            return addition;
        }
        catch
        {
            addition.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var (packs, _) in _places)
        {
            packs.Dispose();
        }
    }

    /// <summary>Searches everywhere, and again if the packs have changed: another program can move the object at the same time.</summary>
    private T? Find<T>(ObjectId id, Func<PackReader, long, T> readPacked, Func<LooseObjectStore, T?> readLoose)
    {
        GitInvalidDataException? error = null;
        for (var i = 0; i < MaxAttempts; i++)
        {
            var versions = _places.Select(p => p.Packs.GetVersion()).ToArray();
            foreach (var (packs, _) in _places)
            {
                try
                {
                    if (packs.Find(id) is { } place)
                    {
                        return readPacked(place.Reader, place.Offset);
                    }
                }
                catch (GitInvalidDataException e)
                {
                    // Another copy can be intact.
                    error ??= e;
                }
            }

            foreach (var (_, loose) in _places)
            {
                try
                {
                    if (readLoose(loose) is { } value)
                    {
                        return value;
                    }
                }
                catch (GitInvalidDataException e)
                {
                    error ??= e;
                }
            }

            var hasChanged = false;
            for (var j = 0; j < versions.Length; j++)
            {
                hasChanged |= _places[j].Packs.Refresh(versions[j]);
            }

            if (!hasChanged)
            {
                break;
            }
        }

        // An object cannot be said to be missing if it can be in a pack that is unusable.
        error ??= _places.SelectMany(p => p.Packs.Errors).FirstOrDefault();
        return error is null ? default : throw new GitInvalidDataException(error.Message, error);
    }

    /// <summary>Shows that an object is still useful, so that "git gc" keeps it.</summary>
    /// <returns>Whether the object is there, and this was possible.</returns>
    private bool Refresh(ObjectId id)
    {
        try
        {
            return _places.Any(p => p.Packs.Find(id)?.Pack.Refresh() == true) || _places.Any(p => p.Loose.Refresh(id));
        }
        catch (GitInvalidDataException)
        {
            // A corrupted index: the object is written again.
            return false;
        }
    }

    private HashSet<ObjectId> ReadShallow()
    {
        var ids = new HashSet<ObjectId>();
        if (ConfigurationLoader.ReadFile(_shallowPath, MaxShallowLength) is not { } content)
        {
            return ids;
        }

        foreach (var line in Encoding.ASCII.GetString(content).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            ids.Add(ObjectId.TryParse(line.AsSpan().TrimEnd('\r'), out var id) && id.Algorithm == Algorithm
                ? id
                : throw new GitInvalidDataException($"The file '{_shallowPath}' is corrupted."));
        }

        return ids;
    }

    /// <summary>The content of the "shallow" file, and what it looked like when it was read.</summary>
    private sealed record ShallowState(IReadOnlySet<ObjectId> Ids, long Length, DateTime Time);
}
