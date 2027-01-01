namespace GitEngineSharp.Features;

internal static class FeatureText
{
    public static string GetName(GitFeature feature) => feature switch
    {
        GitFeature.SshTransport => "The SSH transport",
        GitFeature.GitProtocolTransport => "The git:// transport",
        GitFeature.RemoteHelper => "This remote helper",
        GitFeature.LocalTransport => "Access to a remote repository through a local path",
        GitFeature.Lfs => "Git LFS",
        GitFeature.ExternalFilter => "This external filter",
        GitFeature.Hook => "This hook",
        GitFeature.ExternalDiffOrMergeDriver => "This external diff or merge driver",
        GitFeature.RequiredSignature => "Signing without a function supplied by the application",
        GitFeature.ReplacementReferences => "The use of replacement references",
        GitFeature.PartialClone => "A partial clone",
        GitFeature.SparseCheckout => "Sparse checkout",
        GitFeature.SplitIndex => "A split index",
        GitFeature.SparseIndex => "A sparse index",
        GitFeature.RebaseInstruction => "This rebase instruction",
        GitFeature.RepositoryFormat => "This repository format",
        GitFeature.WorkingTreeEncoding => "This encoding of files",
        GitFeature.MergeRenormalization => "The conversion of files before a merge",
        GitFeature.TransferSetting => "This setting about the exchanges with a server",
        GitFeature.UnencryptedTransport => "The http:// transport without the consent of the application",
        GitFeature.CommitSetting => "This setting or this state about the creation of commits",
        GitFeature.Submodule => "This operation on a submodule",
        _ => throw new ArgumentOutOfRangeException(nameof(feature)),
    };

    /// <summary>The option that ignores the feature, or null if it is not optional.</summary>
    public static string? GetOptionName(GitFeature feature) => feature switch
    {
        GitFeature.Lfs => nameof(GitRepositoryOptions.Lfs),
        GitFeature.ExternalFilter => nameof(GitRepositoryOptions.ExternalFilters),
        GitFeature.Hook => nameof(GitRepositoryOptions.Hooks),
        GitFeature.ExternalDiffOrMergeDriver => nameof(GitRepositoryOptions.ExternalDiffAndMergeDrivers),
        GitFeature.RequiredSignature => nameof(GitRepositoryOptions.RequiredSignatures),
        GitFeature.ReplacementReferences => nameof(GitRepositoryOptions.ReplacementReferences),
        _ => null,
    };
}
