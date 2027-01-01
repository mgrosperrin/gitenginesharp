namespace GitEngineSharp;

/// <summary>Features of Git that this library knows but does not support.</summary>
public enum GitFeature
{
    /// <summary>A remote repository reached through SSH.</summary>
    SshTransport,

    /// <summary>A remote repository reached through the "git://" protocol, which is neither encrypted nor authenticated.</summary>
    GitProtocolTransport,

    /// <summary>A remote repository reached through an external program, named by the scheme of its URL.</summary>
    RemoteHelper,

    /// <summary>A remote repository designated by a path or a "file://" URL.</summary>
    LocalTransport,

    /// <summary>Git LFS. Optional: see <see cref="GitRepositoryOptions.Lfs"/>.</summary>
    Lfs,

    /// <summary>A "clean" or "smudge" filter. Optional: see <see cref="GitRepositoryOptions.ExternalFilters"/>.</summary>
    ExternalFilter,

    /// <summary>A hook. Optional: see <see cref="GitRepositoryOptions.Hooks"/>.</summary>
    Hook,

    /// <summary>
    /// An external diff or merge driver. Optional: see <see cref="GitRepositoryOptions.ExternalDiffAndMergeDrivers"/>.
    /// </summary>
    ExternalDiffOrMergeDriver,

    /// <summary>
    /// A signature that the configuration requires and that the application does not provide.
    /// Optional: see <see cref="GitRepositoryOptions.RequiredSignatures"/>.
    /// </summary>
    RequiredSignature,

    /// <summary>Replacement references. Optional: see <see cref="GitRepositoryOptions.ReplacementReferences"/>.</summary>
    ReplacementReferences,

    /// <summary>A repository in which some objects are deliberately missing.</summary>
    PartialClone,

    /// <summary>A working tree that contains only some of the files.</summary>
    SparseCheckout,

    /// <summary>An index stored in several files.</summary>
    SplitIndex,

    /// <summary>An index in which some directories are collapsed.</summary>
    SparseIndex,

    /// <summary>An instruction of a rebase in progress, such as "exec".</summary>
    RebaseInstruction,

    /// <summary>A repository whose format version or extension is unknown.</summary>
    RepositoryFormat,

    /// <summary>
    /// An encoding of the attribute "working-tree-encoding" that .NET does not provide, or that it does not convert exactly like Git.
    /// </summary>
    WorkingTreeEncoding,

    /// <summary>The setting "merge.renormalize", which converts the versions of a file before merging them.</summary>
    MergeRenormalization,

    /// <summary>A setting of Git that changes how to exchange with a server, such as "http.proxy" or "remote.origin.mirror".</summary>
    TransferSetting,

    /// <summary>A remote repository whose configured URL is not encrypted, unless the application accepts it.</summary>
    UnencryptedTransport,

    /// <summary>
    /// What changes how Git creates a commit, such as "i18n.commitEncoding", or the changes that "git merge --autostash" has set aside.
    /// </summary>
    CommitSetting,

    /// <summary>An operation on the files or on the settings of a submodule.</summary>
    Submodule,
}
