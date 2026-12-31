namespace GitEngineSharp;

/// <summary>Options chosen when a repository is opened, created, cloned or reached remotely.</summary>
/// <remarks>
/// Each property concerns a feature of Git that is not supported, but without which operations still make sense.
/// By default, an operation that needs one of them fails before changing anything.
/// </remarks>
public sealed record GitRepositoryOptions
{
    /// <summary>
    /// Git LFS. If ignored, contents are read and written as they are: a checkout gives the LFS pointer,
    /// and an added file is stored in full in the history, even if it is very large.
    /// </summary>
    public GitUnsupportedFeatureBehavior Lfs { get; init; }

    /// <summary>
    /// External filters other than LFS. If ignored, contents are not transformed,
    /// even if the configuration declares the filter as required.
    /// </summary>
    public GitUnsupportedFeatureBehavior ExternalFilters { get; init; }

    /// <summary>Hooks. If ignored, they are not run, including those that could have refused the operation.</summary>
    public GitUnsupportedFeatureBehavior Hooks { get; init; }

    /// <summary>External diff and merge drivers. If ignored, the built-in engine is used.</summary>
    public GitUnsupportedFeatureBehavior ExternalDiffAndMergeDrivers { get; init; }

    /// <summary>Signatures required by the configuration. If ignored, objects are created without a signature.</summary>
    public GitUnsupportedFeatureBehavior RequiredSignatures { get; init; }

    /// <summary>Replacement references. If ignored, the original objects are used.</summary>
    public GitUnsupportedFeatureBehavior ReplacementReferences { get; init; }

    /// <summary>Whether operations act as if the feature were not configured. Always false if it is not optional.</summary>
    internal bool IsIgnored(GitFeature feature)
    {
        var behavior = feature switch
        {
            GitFeature.Lfs => Lfs,
            GitFeature.ExternalFilter => ExternalFilters,
            GitFeature.Hook => Hooks,
            GitFeature.ExternalDiffOrMergeDriver => ExternalDiffAndMergeDrivers,
            GitFeature.RequiredSignature => RequiredSignatures,
            GitFeature.ReplacementReferences => ReplacementReferences,
            _ => GitUnsupportedFeatureBehavior.Error,
        };
        return behavior == GitUnsupportedFeatureBehavior.Ignore;
    }
}
