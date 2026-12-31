using GitEngineSharp.Packs;

namespace GitEngineSharp.Repositories;

/// <summary>
/// The packs of an "objects" directory. Several threads can use it, while other programs add packs and delete those that they have replaced.
/// </summary>
internal sealed class PackDirectory(
    string directory, GitHashAlgorithm algorithm, bool usesMultiPackIndex, PackLimits limits, PackCache cache) : IDisposable
{
    private const string MultiPackIndexName = "multi-pack-index";

    private readonly Lock _lock = new();
    private volatile State? _state;

    // Successive objects are often in the same pack.
    private volatile DiskPack? _last;

    /// <summary>The packs that cannot be used.</summary>
    public IEnumerable<GitInvalidDataException> Errors =>
        _state?.Packs.Values.Select(p => p.Error).OfType<GitInvalidDataException>() ?? [];

    /// <summary>Finds the pack that contains an object, or returns null if there is none among those that are known.</summary>
    /// <exception cref="GitInvalidDataException">An index is corrupted.</exception>
    public (DiskPack Pack, PackReader Reader, long Offset)? Find(ObjectId id)
    {
        var state = _state ?? Load().State;
        if (_last is { } last && last.Find(id) is { } place)
        {
            return (last, place.Reader, place.Offset);
        }

        if (state.Index?.FindPack(id) is { } name)
        {
            // If this pack no longer exists, the object is in another one.
            var pack = state.Packs.GetValueOrDefault(name);
            return pack?.Find(id) is { } indexed ? Select(pack, indexed) : Search(state.Packs.Values, id);
        }

        return Search(state.Others, id);
    }

    /// <summary>Looks for packs that were added or deleted.</summary>
    /// <returns>Whether something has changed.</returns>
    public bool Refresh() => Load().HasChanged;

    public void Dispose()
    {
        lock (_lock)
        {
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

    private (State State, bool HasChanged) Load()
    {
        lock (_lock)
        {
            var names = new Dictionary<string, Stamp>();
            Stamp? indexStamp = null;
            var folder = new DirectoryInfo(directory);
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

            var old = _state;
            var isSame = old is not null
                && old.IndexStamp == indexStamp
                && old.Stamps.Count == names.Count
                && names.All(n => old.Stamps.TryGetValue(n.Key, out var stamp) && stamp == n.Value && !old.Packs[n.Key].IsDeleted);
            if (isSame)
            {
                return (old!, false);
            }

            // The packs and the index that are replaced stay open as long as another thread uses them.
            var packs = names.ToDictionary(
                n => n.Key,
                n => old is not null && old.Stamps.TryGetValue(n.Key, out var stamp) && stamp == n.Value && !old.Packs[n.Key].IsDeleted
                    ? old.Packs[n.Key]
                    : new DiskPack(Path.Join(directory, n.Key), algorithm, limits, cache));
            var index = old is not null && old.IndexStamp == indexStamp ? old.Index : OpenMultiPackIndex(indexStamp);
            var indexed = index?.PackNames.ToHashSet() ?? [];
            var state = new State(packs, names, [.. packs.Where(p => !indexed.Contains(p.Key)).Select(p => p.Value)], index, indexStamp);
            _last = null;
            _state = state;
            return (state, true);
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
    private sealed record State(
        Dictionary<string, DiskPack> Packs, Dictionary<string, Stamp> Stamps, DiskPack[] Others, MultiPackIndex? Index, Stamp? IndexStamp);
}
