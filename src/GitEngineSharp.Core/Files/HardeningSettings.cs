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

    private static readonly (string Name, Parts Parts)[] Names =
    [
        ("loose-object", Parts.LooseObject),
        ("pack", Parts.Pack),
        ("pack-metadata", Parts.PackMetadata),
        ("commit-graph", Parts.CommitGraph),
        ("index", Parts.Index),
        ("reference", Parts.Reference),
        ("objects", Objects),
        ("derived-metadata", DerivedMetadata),
        ("committed", Objects | Parts.Reference),
        ("added", Objects | Parts.Reference | Parts.Index),
        ("all", Objects | DerivedMetadata | Parts.Index | Parts.Reference),
    ];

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
        var parts = Default;
        if (configuration.GetString("core.fsync") is { } text)
        {
            parts = Parse(text);
        }

        // An old setting, which still has an effect, whatever the other one says.
        if (configuration.GetBoolean("core.fsyncObjectFiles") == true)
        {
            parts |= Parts.LooseObject;
        }

        return new HardeningSettings(parts);
    }

    private static Parts Parse(string text)
    {
        var (start, added, removed) = (Default, Parts.None, Parts.None);
        var items = text.Split(',').Select(item => item.TrimStart([' ', '\t', '\r', '\n'])).ToList();
        for (var i = 0; i < items.Count; i++)
        {
            // Git only recognizes "none" in the last position.
            if (items[i] == "none" && i == items.Count - 1)
            {
                start = Parts.None;
                continue;
            }

            var isRemoved = items[i].StartsWith('-');
            var name = items[i][(isRemoved ? 1 : 0)..];
            if (name.Length == 0)
            {
                if (isRemoved)
                {
                    // Git ignores what follows a dash alone.
                    break;
                }

                continue;
            }

            // Names can be abbreviated, and then designate several parts. An unknown one belongs to another version of Git.
            var parts = Names.Where(n => n.Name.StartsWith(name, StringComparison.Ordinal))
                .Aggregate(Parts.None, (all, n) => all | n.Parts);
            added |= isRemoved ? Parts.None : parts;
            removed |= isRemoved ? parts : Parts.None;
        }

        return (start & ~removed) | added;
    }
}
