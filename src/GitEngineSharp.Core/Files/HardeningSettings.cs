namespace GitEngineSharp.Files;

/// <summary>
/// Which new files must be physically written on the disk before going on, so that they survive a power failure: "core.fsync".
/// </summary>
/// <remarks>"core.fsyncMethod" only chooses between speed and safety on some systems. The safest method is always used.</remarks>
internal sealed class HardeningSettings
{
    private const Parts Objects = Parts.LooseObject | Parts.Pack;
    private const Parts DerivedMetadata = Parts.PackMetadata | Parts.CommitGraph;
    private const Parts Default = Parts.Pack | DerivedMetadata;

    private readonly Parts _parts;

    private HardeningSettings(Parts parts) => _parts = parts;

    [Flags]
    private enum Parts
    {
        None = 0,
        LooseObject = 1,
        Pack = 2,
        PackMetadata = 4,
        CommitGraph = 8,
        Index = 16,
        Reference = 32,
    }

    public bool IncludesLooseObjects => _parts.HasFlag(Parts.LooseObject);

    public bool IncludesPacks => _parts.HasFlag(Parts.Pack);

    public bool IncludesPackIndexes => _parts.HasFlag(Parts.PackMetadata);

    public bool IncludesIndex => _parts.HasFlag(Parts.Index);

    public bool IncludesReferences => _parts.HasFlag(Parts.Reference);

    public static HardeningSettings Read(GitConfiguration configuration)
    {
        // An old setting, which still has an effect.
        var parts = Default;
        if (configuration.GetBoolean("core.fsyncObjectFiles") == true)
        {
            parts |= Parts.LooseObject;
        }

        if (configuration.GetString("core.fsync") is not { } text)
        {
            return new HardeningSettings(parts);
        }

        var (added, removed) = (Parts.None, Parts.None);
        parts = Default;
        foreach (var item in text.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (item == "none")
            {
                parts = Parts.None;
                continue;
            }

            // An unknown part belongs to another version of Git.
            var isRemoved = item[0] == '-';
            var part = GetParts(isRemoved ? item[1..] : item);
            added |= isRemoved ? Parts.None : part;
            removed |= isRemoved ? part : Parts.None;
        }

        return new HardeningSettings((parts & ~removed) | added);
    }

    private static Parts GetParts(string name) => name switch
    {
        "loose-object" => Parts.LooseObject,
        "pack" => Parts.Pack,
        "pack-metadata" => Parts.PackMetadata,
        "commit-graph" => Parts.CommitGraph,
        "index" => Parts.Index,
        "reference" => Parts.Reference,
        "objects" => Objects,
        "committed" => Objects | Parts.Reference,
        "derived-metadata" => DerivedMetadata,
        "added" => Objects | Parts.Reference | Parts.Index,
        "all" => Objects | DerivedMetadata | Parts.Index | Parts.Reference,
        _ => Parts.None,
    };
}
