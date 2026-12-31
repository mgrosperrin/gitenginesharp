using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>How to read and write the objects of a repository on the disk.</summary>
internal sealed record DiskObjectOptions
{
    /// <summary>How to write an object that has its own file.</summary>
    public LooseObjectOptions Loose { get; init; } = new();

    public required HardeningSettings Hardening { get; init; }

    /// <summary>Whether to write the file that gives the objects of a pack in their order.</summary>
    public bool WritesReverseIndex { get; init; } = true;

    /// <summary>Whether to use the index that is common to several packs.</summary>
    public bool UsesMultiPackIndex { get; init; } = true;

    /// <summary>Reads the settings of a repository.</summary>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public static DiskObjectOptions Read(GitConfiguration configuration) => new()
    {
        Loose = LooseObjectOptions.Read(configuration),
        Hardening = HardeningSettings.Read(configuration),
        WritesReverseIndex = configuration.GetBoolean("pack.writeReverseIndex") ?? true,
        UsesMultiPackIndex = configuration.GetBoolean("core.multiPackIndex") ?? true,
    };
}
