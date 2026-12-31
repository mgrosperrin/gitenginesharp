using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The packs of an "objects" directory. Several threads can use it, while other programs add packs and delete those that they have replaced.
/// </summary>
internal sealed class PackDirectory(
    string directory, GitHashAlgorithm algorithm, bool usesMultiPackIndex, PackLimits limits, PackCache cache) : IDisposable
{
    private const string MultiPackIndexName = "multi-pack-index";

    // The dates of files are not precise on all systems: if a directory was just changed, another change can give the same date.
    private static readonly TimeSpan MinAge = TimeSpan.FromSeconds(3);

    private readonly Lock _lock = new();
    private volatile State? _state;
    private bool _isDisposed;

    // Successive objects are often in the same pack.
    private volatile DiskPack? _last;

    /// <summary>The packs that cannot be used.</summary>
    public IEnumerable<GitInvalidDataException> Errors =>
        _state?.Packs.Values.Select(p => p.Error).OfType<GitInvalidDataException>() ?? [];

    /// <summary>Finds the pack that contains an object, or returns null if there is none among those that are known.</summary>
    /// <exception cref="GitInvalidDataException">An index is corrupted.</exception>
    public (DiskPack Pack, PackReader Reader, long Offset)? Find(ObjectId id)
    {
        var state = _state ?? Load();
        if (_last is { } last && last.Find(id) is { } place)
        {
            return (last, place.Reader, place.Offset);
        }

        if (FindIndexed(state, id) is { } name)
        {
            // If this pack no longer exists, the object is in another one.
            var pack = state.Packs.GetValueOrDefault(name);
            return pack?.Find(id) is { } indexed ? Select(pack, indexed) : Search(state.Packs.Values, id);
        }

        return Search(state.Others, id);
    }

    /// <summary>Identifies the packs that are known now, to be given to <see cref="Refresh"/> after a search.</summary>
    public object GetVersion() => _state ?? Load();

    /// <summary>Looks for packs that were added or deleted.</summary>
    /// <param name="version">What was known before the search, or null.</param>
    /// <returns>Whether something has changed since, even if another thread has seen it first.</returns>
    public bool Refresh(object? version) => !ReferenceEquals(Load(), version);

    public void Dispose()
    {
        lock (_lock)
        {
            _isDisposed = true;
            _last = null;
            if (_state is { } state)
            {
                foreach (var pack in state.Packs.Values)
                {
                    pack.Dispose();
                }

                state.Index?.Dispose();
            }
        }
    }

    private static string? FindIndexed(State state, ObjectId id)
    {
        try
        {
            return state.Index?.FindPack(id);
        }
        catch (GitInvalidDataException)
        {
            // The index of each pack is enough: this one, which is not in the list, makes all of them be searched.
            return "";
        }
    }

    private (DiskPack Pack, PackReader Reader, long Offset)? Search(IEnumerable<DiskPack> packs, ObjectId id)
    {
        foreach (var pack in packs)
        {
            if (pack.Find(id) is { } place)
            {
                return Select(pack, place);
            }
        }

        return null;
    }

    private (DiskPack Pack, PackReader Reader, long Offset) Select(DiskPack pack, (PackReader Reader, long Offset) place)
    {
        _last = pack;
        return (pack, place.Reader, place.Offset);
    }

    private State Load()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            var names = new Dictionary<string, Stamp>();
            Stamp? indexStamp = null;
            var folder = new DirectoryInfo(directory);
            var old = _state;
            var time = folder.Exists ? folder.LastWriteTimeUtc : default;
            if (old is not null && old.IsStable && old.Time == time && !old.Packs.Values.Any(p => p.IsDeleted))
            {
                return old;
            }

            var isStable = time < DateTime.UtcNow - MinAge;
            if (folder.Exists)
            {
                var files = folder.GetFiles();
                var packNames = files.Where(f => f.Extension == ".pack").Select(f => Path.GetFileNameWithoutExtension(f.Name)).ToHashSet();
                foreach (var file in files)
                {
                    if (file.Extension == ".idx" && packNames.Contains(Path.GetFileNameWithoutExtension(file.Name)))
                    {
                        names[Path.GetFileNameWithoutExtension(file.Name)] = Stamp.Read(file);
                    }
                    else if (usesMultiPackIndex && file.Name == MultiPackIndexName)
                    {
                        indexStamp = Stamp.Read(file);
                    }
                }
            }

            var isSame = old is not null
                && old.IndexStamp == indexStamp
                && old.Stamps.Count == names.Count
                && names.All(n => old.Stamps.TryGetValue(n.Key, out var stamp) && stamp == n.Value && !old.Packs[n.Key].IsDeleted);
            if (isSame)
            {
                _state = old! with { Time = time, IsStable = isStable };
                return old;
            }

            // The packs and the index that are replaced stay open as long as another thread uses them.
            var packs = names.ToDictionary(
                n => n.Key,
                n => old is not null && old.Stamps.TryGetValue(n.Key, out var stamp) && stamp == n.Value && !old.Packs[n.Key].IsDeleted
                    ? old.Packs[n.Key]
                    : new DiskPack(Path.Join(directory, n.Key), algorithm, limits, cache));
            var index = old is not null && old.IndexStamp == indexStamp ? old.Index : OpenMultiPackIndex(indexStamp);
            var indexed = index?.PackNames.ToHashSet() ?? [];
            var state = new State(packs, names, [.. packs.Where(p => !indexed.Contains(p.Key)).Select(p => p.Value)], index, indexStamp, time, isStable);
            _last = null;
            _state = state;
            return state;
        }
    }

    private MultiPackIndex? OpenMultiPackIndex(Stamp? stamp)
    {
        try
        {
            return stamp is null ? null : new MultiPackIndex(Path.Join(directory, MultiPackIndexName), algorithm);
        }
        catch (Exception e) when (e is IOException or GitInvalidDataException)
        {
            // This file only saves time: without it, the index of each pack is used.
            return null;
        }
    }

    private readonly record struct Stamp(long Length, DateTime Time)
    {
        public static Stamp Read(FileInfo file) => file.Exists ? new Stamp(file.Length, file.LastWriteTimeUtc) : default;
    }

    /// <param name="Packs">All the packs, by name.</param>
    /// <param name="Stamps">What their index looked like.</param>
    /// <param name="Others">The packs that the common index does not concern.</param>
    /// <param name="Index">The common index, or null if there is none.</param>
    /// <param name="IndexStamp">What it looked like, or null.</param>
    /// <param name="Time">When the directory was changed.</param>
    /// <param name="IsStable">Whether any later change will give another time.</param>
    private sealed record State(
        Dictionary<string, DiskPack> Packs, Dictionary<string, Stamp> Stamps, DiskPack[] Others, MultiPackIndex? Index, Stamp? IndexStamp, DateTime Time, bool IsStable);
}
