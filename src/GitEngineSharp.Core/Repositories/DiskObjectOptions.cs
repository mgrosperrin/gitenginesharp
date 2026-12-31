using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>How to read and write the objects of a repository on the disk.</summary>
internal sealed record DiskObjectOptions
{
    private const long DefaultUnpackLimit = 100;

    /// <summary>How to write an object that has its own file.</summary>
    public LooseObjectOptions Loose { get; init; } = new();

    public required HardeningSettings Hardening { get; init; }

    /// <summary>Whether to write the file that gives the objects of a pack in their order.</summary>
    public bool WritesReverseIndex { get; init; } = true;

    /// <summary>Whether to use the index that is common to several packs.</summary>
    public bool UsesMultiPackIndex { get; init; } = true;

    /// <summary>The number of objects from which a pack received from a server is kept, instead of being split into one file per object.</summary>
    public long UnpackLimit { get; init; } = DefaultUnpackLimit;

    /// <summary>Reads the settings of a repository.</summary>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public static DiskObjectOptions Read(GitConfiguration configuration) => new()
    {
        Loose = LooseObjectOptions.Read(configuration),
        Hardening = HardeningSettings.Read(configuration),
        WritesReverseIndex = configuration.GetBoolean("pack.writeReverseIndex") ?? true,
        UsesMultiPackIndex = configuration.GetBoolean("core.multiPackIndex") ?? true,

        // Like Git, a negative number is as if there was none.
        UnpackLimit = configuration.GetInteger("fetch.unpackLimit") is >= 0 and var limit ? limit
            : configuration.GetInteger("transfer.unpackLimit") is >= 0 and var general ? general
            : DefaultUnpackLimit,
    };
}
