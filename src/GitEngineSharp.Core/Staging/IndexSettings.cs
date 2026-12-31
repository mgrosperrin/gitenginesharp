using GitEngineSharp.Files;

namespace GitEngineSharp.Staging;

/// <summary>How the configuration asks to write the index.</summary>
internal sealed record IndexSettings
{
    /// <summary>The version of a new index. That of an existing one does not change.</summary>
    public int Version { get; init; } = IndexFormat.MinVersion;

    /// <summary>Whether the checksum is not computed.</summary>
    public bool SkipsHash { get; init; }

    /// <summary>Whether to wait until the disk has really written the file.</summary>
    public bool IsHardened { get; init; }

    /// <summary>The permissions of a shared repository, or null for the default ones.</summary>
    public SharedPermissions? Permissions { get; init; }

    /// <summary>What prevents this library from writing the index, or null.</summary>
    public (GitFeature Feature, string Key)? UnsupportedFeature { get; init; }

    /// <summary>Reads the settings of a repository.</summary>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public static IndexSettings Read(GitConfiguration configuration)
    {
        var hasManyFiles = configuration.GetBoolean("feature.manyFiles") ?? false;
        var version = configuration.GetInteger("index.version") ?? (hasManyFiles ? IndexFormat.CompressedVersion : IndexFormat.MinVersion);
        return new IndexSettings
        {
            // Like Git, does not fail because of a version that only another program knows.
            Version = version is >= IndexFormat.MinVersion and <= IndexFormat.CompressedVersion ? (int)version : IndexFormat.MinVersion,
            SkipsHash = configuration.GetBoolean("index.skipHash") ?? hasManyFiles,
            IsHardened = HardeningSettings.Read(configuration).IncludesIndex,
            Permissions = SharedPermissions.Read(configuration),
            UnsupportedFeature = FindUnsupportedFeature(configuration),
        };
    }

    private static (GitFeature Feature, string Key)? FindUnsupportedFeature(GitConfiguration configuration)
    {
        const string SplitKey = "core.splitIndex";
        const string SparseKey = "index.sparse";
        if (configuration.GetBoolean(SplitKey) == true)
        {
            return (GitFeature.SplitIndex, SplitKey);
        }

        // Without the two other settings, Git ignores this one.
        var isSparse = configuration.GetBoolean(SparseKey) == true
            && configuration.GetBoolean("core.sparseCheckout") == true
            && configuration.GetBoolean("core.sparseCheckoutCone") != false;
        return isSparse ? (GitFeature.SparseIndex, SparseKey) : null;
    }
}
