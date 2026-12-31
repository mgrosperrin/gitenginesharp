using GitEngineSharp.Configuration;
using GitEngineSharp.References;

namespace GitEngineSharp.Fetching;

/// <summary>What to retrieve, from the options and from the configuration of the repository.</summary>
internal sealed class FetchSettings
{
    public const string DefaultRemoteName = "origin";

    private const string TagRule = "refs/tags/*:refs/tags/*";

    private FetchSettings(GitFetchOptions options, string remoteName)
    {
        Validate(options, remoteName);
        RemoteName = remoteName;
        Branches = options.Branches?.Distinct().ToList();
        Depth = options.Depth;
        MaxPackLength = options.MaxPackLength;
        Tags = options.Tags ?? GitTagFetchMode.Following;
        Prune = options.Prune == true;
        Rules = [Refspec.Parse($"+refs/heads/*:refs/remotes/{remoteName}/*")];
    }

    /// <summary>The name of the server in the repository.</summary>
    public string RemoteName { get; }

    /// <summary>The short names of the branches, or null for those of the <see cref="Rules"/>.</summary>
    public IReadOnlyList<string>? Branches { get; }

    /// <summary>What to store, and under which names.</summary>
    public IReadOnlyList<Refspec> Rules { get; private init; }

    /// <summary>The names of the references that "git pull" would merge, complete or not. Null if the current branch has no such setting.</summary>
    public IReadOnlyList<GitPath>? MergedNames { get; private init; }

    /// <summary>Whether <see cref="MergedNames"/> are those of this server.</summary>
    public bool IsMergedServer { get; private init; }

    public GitTagFetchMode Tags { get; private init; }

    public bool Prune { get; private init; }

    public int? Depth { get; }

    public long MaxPackLength { get; }

    /// <summary>The rule that stores all the tags. An existing tag never changes.</summary>
    public static Refspec AllTags { get; } = Refspec.Parse(TagRule);

    /// <summary>Settings that do not depend on a repository.</summary>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    public static FetchSettings Create(GitFetchOptions options, string? remoteName = null) =>
        new(options, options.RemoteName ?? remoteName ?? DefaultRemoteName);

    /// <summary>Settings for a clone to the disk.</summary>
    /// <param name="options">The options.</param>
    /// <param name="configuration">The configuration of the user.</param>
    /// <param name="isBare">Whether the branches of the clone are those of the server.</param>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    public static FetchSettings CreateForClone(GitFetchOptions options, GitConfiguration configuration, bool isBare)
    {
        var settings = Create(options, configuration.GetString("clone.defaultRemoteName"));
        return isBare ? new FetchSettings(options, settings.RemoteName) { Rules = [Refspec.Parse("+refs/heads/*:refs/heads/*")] } : settings;
    }

    /// <summary>Settings for a repository. As Git, uses what its configuration says about the server.</summary>
    /// <param name="options">The options, which prevail over the configuration.</param>
    /// <param name="remoteName">The name of the server if the options do not give it, or null for the default one.</param>
    /// <param name="repository">The repository.</param>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static FetchSettings Read(GitFetchOptions options, string? remoteName, GitRepository repository)
    {
        var name = options.RemoteName ?? remoteName ?? DefaultRemoteName;
        if (repository.Configuration is not { } configuration)
        {
            return new FetchSettings(options, name);
        }

        var tags = options.Tags ?? configuration.GetString($"remote.{name}.tagopt") switch
        {
            "--tags" => GitTagFetchMode.All,
            "--no-tags" => GitTagFetchMode.None,
            _ => GitTagFetchMode.Following,
        };
        var prune = options.Prune ?? configuration.GetBoolean($"remote.{name}.prune") ?? configuration.GetBoolean("fetch.prune") ?? false;
        var rules = configuration.GetAll($"remote.{name}.fetch").Select(e => Refspec.Parse(e.Value ?? "")).ToList();
        if (rules.Count == 0 && configuration.GetAll($"remote.{name}.url").Count == 0)
        {
            // The configuration does not know this server.
            rules.Add(Refspec.Parse($"+refs/heads/*:refs/remotes/{name}/*"));
        }

        var prunesTags = configuration.GetBoolean($"remote.{name}.prunetags") ?? configuration.GetBoolean("fetch.prunetags") ?? false;
        if (prune && prunesTags && options.Branches is null && options.Tags is null)
        {
            rules.Add(AllTags);
        }

        string? merged = null;
        if (repository.FindReference("HEAD")?.SymbolicTarget is { } head && head.Bytes.StartsWith("refs/heads/"u8))
        {
            merged = head.ToString()["refs/heads/".Length..];
        }

        var mergedNames = merged is null
            ? []
            : configuration.GetAll($"branch.{merged}.merge").Where(e => !string.IsNullOrEmpty(e.Value)).Select(e => new GitPath(e.Value!)).ToList();
        return new FetchSettings(options, name)
        {
            Rules = rules,
            Tags = tags,
            Prune = prune,
            MergedNames = mergedNames.Count == 0 ? null : mergedNames,
            IsMergedServer = merged is not null && configuration.GetString($"branch.{merged}.remote") == name,
        };
    }

    /// <summary>The local name of a reference of the server, or null if it is not stored.</summary>
    public GitPath? GetDestination(GitPath name) => Rules.Any(r => r.IsNegative && r.Matches(name))
        ? null
        : Rules.Where(r => !r.IsNegative).Select(r => r.GetDestination(name)).FirstOrDefault(d => d is not null);

    /// <summary>The start of the names of the references to ask for.</summary>
    public IEnumerable<GitPath> GetPrefixes()
    {
        IEnumerable<GitPath> names = Branches is not null
            ? Branches.Select(b => new GitPath("refs/heads/" + b))
            : Rules.Where(r => !r.IsNegative)
                .SelectMany(r => r.IsPattern ? [new GitPath(r.Source.Memory[..r.Source.Bytes.IndexOf((byte)'*')])] : r.GetSourceNames())
                .Concat((MergedNames ?? []).SelectMany(Refspec.GetFullNames));
        return ["HEAD", .. names, .. Tags == GitTagFetchMode.None ? Array.Empty<GitPath>() : ["refs/tags/"]];
    }

    private static void Validate(GitFetchOptions options, string remoteName)
    {
        if (remoteName.Contains('*', StringComparison.Ordinal) || !ReferenceNameRules.IsValid(new GitPath($"refs/remotes/{remoteName}/HEAD").Bytes))
        {
            throw new ArgumentException("The name of the server is invalid.", nameof(options));
        }

        if (options.Branches is { } branches
            && (branches.Count == 0 || branches.Any(b => b is null || !ReferenceNameRules.IsValid(new GitPath("refs/heads/" + b).Bytes))))
        {
            throw new ArgumentException("There is no branch, or the name of a branch is invalid.", nameof(options));
        }

        if (options.Depth <= 0 || options.MaxPackLength <= 0 || (options.Tags is { } tags && !Enum.IsDefined(tags)))
        {
            throw new ArgumentException("The depth, the maximum length or the tag mode is invalid.", nameof(options));
        }
    }
}
