using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>How to write the file of an object.</summary>
/// <param name="CompressionLevel">From 0 (none) to 9 (best), or -1 for the default of the compression library.</param>
/// <param name="IsHardened">Whether to wait until the disk has really written the file.</param>
/// <param name="Permissions">The permissions of a shared repository, or null for the default ones.</param>
internal sealed record LooseObjectOptions(int CompressionLevel = 1, bool IsHardened = false, SharedPermissions? Permissions = null)
{
    /// <summary>Reads the settings of a repository.</summary>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public static LooseObjectOptions Read(GitConfiguration configuration)
    {
        const string Key = "core.looseCompression";
        var level = configuration.GetInteger(Key) ?? configuration.GetInteger("core.compression") ?? 1;
        return level is >= -1 and <= 9
            ? new LooseObjectOptions((int)level, HardeningSettings.Read(configuration).IncludesLooseObjects, SharedPermissions.Read(configuration))
            : throw new GitInvalidDataException($"The compression level {level} of the configuration is not between -1 and 9.");
    }
}
