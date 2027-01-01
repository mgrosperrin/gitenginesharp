using GitEngineSharp.Attributes;
using GitEngineSharp.Configuration;

namespace GitEngineSharp.Merging;

/// <summary>How to merge: what the options give, then the configuration of the repository, then the default values of Git.</summary>
internal sealed class MergeSettings
{
    private const int DefaultRenameLimit = 7000;

    private readonly GitConfiguration? _configuration;

    /// <param name="repository">The repository. In memory, it has no configuration.</param>
    /// <param name="options">The options.</param>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public MergeSettings(GitRepository repository, GitTreeMergeOptions options)
    {
        Options = options;
        RepositoryOptions = options.RepositoryOptions ?? repository.Options;
        _configuration = repository.Configuration;
        ConflictStyle = options.ConflictStyle ?? ReadConflictStyle();
        DetectRenames = options.DetectRenames ?? ReadRenames("merge.renames") ?? ReadRenames("diff.renames") ?? true;
        RenameLimit = options.RenameLimit ?? ReadRenameLimit();
        DirectoryRenames = options.DirectoryRenames ?? ReadDirectoryRenames();
        DefaultDriver = _configuration?.GetString("merge.default");
        IgnoresCase = _configuration?.GetBoolean("core.ignoreCase") ?? false;
        AttributeSources = repository.Disk is { } disk
            ? AttributeSources.Load(disk.Configuration.Sources, disk.Configuration, disk.Location.CommonDirectory, disk.WorkTree)
            : null;
    }

    /// <summary>What does not depend on the configuration.</summary>
    public GitTreeMergeOptions Options { get; }

    public GitRepositoryOptions RepositoryOptions { get; }

    public GitConflictStyle ConflictStyle { get; }

    public bool DetectRenames { get; }

    /// <summary>How many files to compare, or 0 for no limit.</summary>
    public int RenameLimit { get; }

    public GitDirectoryRenameBehavior DirectoryRenames { get; }

    /// <summary>What merges the files without an attribute "merge", or null for the merge line by line.</summary>
    public string? DefaultDriver { get; }

    /// <summary>The attributes files that are not in the tree, or null if the repository is in memory.</summary>
    public AttributeSources? AttributeSources { get; }

    /// <summary>Whether the patterns of the attributes ignore the case.</summary>
    public bool IgnoresCase { get; }

    /// <summary>
    /// Whether a name given by an attribute is that of an external program. The configuration can also give one to the built-in names. Without a
    /// configuration, all the other names are supposed to be.
    /// </summary>
    public bool IsExternalDriver(string name) => _configuration is null
        ? name is not ("text" or "binary" or "union")
        : !name.AsSpan().ContainsAny('\n', '\0')
            && Array.Exists(["driver", "name", "recursive"], k => _configuration.GetAll($"merge.{name}.{k}").Count > 0);

    private GitConflictStyle ReadConflictStyle() => _configuration?.GetString("merge.conflictStyle") switch
    {
        null or "merge" => GitConflictStyle.Merge,
        "diff3" => GitConflictStyle.Diff3,
        "zdiff3" => GitConflictStyle.ZealousDiff3,
        var style => throw new GitInvalidDataException($"The style '{UntrustedText.Neutralize(style)}' of 'merge.conflictStyle' is unknown."),
    };

    /// <summary>Reads whether to look for renames. Copies are not used by a merge, but they include renames.</summary>
    private bool? ReadRenames(string key) =>
        _configuration?.GetAll(key) is [.., { Value: { } value }] && value.ToUpperInvariant() is "COPY" or "COPIES"
            ? true
            : _configuration?.GetBoolean(key);

    private int ReadRenameLimit()
    {
        var limit = _configuration?.GetInteger("merge.renameLimit") ?? _configuration?.GetInteger("diff.renameLimit") ?? DefaultRenameLimit;

        // In Git, a negative number means that there is no setting.
        return limit < 0 ? DefaultRenameLimit : (int)Math.Min(limit, int.MaxValue);
    }

    /// <summary>As in Git, an unknown value is the default one.</summary>
    private GitDirectoryRenameBehavior ReadDirectoryRenames()
    {
        const string Key = "merge.directoryRenames";
        return _configuration?.GetAll(Key) is not [.., var entry] ? GitDirectoryRenameBehavior.Conflict
            : ConfigurationValue.ParseBoolean(entry.Value) switch
            {
                true => GitDirectoryRenameBehavior.Follow,
                false => GitDirectoryRenameBehavior.Ignore,
                null => GitDirectoryRenameBehavior.Conflict,
            };
    }
}
