using GitEngineSharp.Configuration;
using GitEngineSharp.References;
using GitEngineSharp.Remotes;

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
        LogName = remoteName;
        Branches = options.Branches?.Distinct().ToList();
        Depth = options.Depth;
        MaxPackLength = options.MaxPackLength;
        Tags = options.Tags ?? GitTagFetchMode.Following;
        Prune = options.Prune == true;
        Rules = [Refspec.Parse($"+refs/heads/*:refs/remotes/{remoteName}/*")];
    }

    /// <summary>The name of the server in the repository.</summary>
    public string RemoteName { get; }

    /// <summary>What designates the server in the logs of the references: its name, or its URL if it has none.</summary>
    public string LogName { get; private init; }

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

    /// <summary>How to remember the current branch of the server, or null not to change anything.</summary>
    public RemoteHead? RemoteHead { get; private init; }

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
    /// <param name="remoteName">
    /// The name of the server if the options do not give it, or null if it is only known by its URL. As with "git fetch" and a URL, even that
    /// of a server of the configuration, a repository on the disk then stores no branch.
    /// </param>
    /// <param name="url">The URL of the server, without credentials.</param>
    /// <param name="repository">The repository.</param>
    /// <exception cref="ArgumentException">An option is invalid.</exception>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static FetchSettings Read(GitFetchOptions options, string? remoteName, string url, GitRepository repository)
    {
        var name = options.RemoteName ?? remoteName ?? DefaultRemoteName;
        if (repository.Configuration is not { } configuration)
        {
            return new FetchSettings(options, name);
        }

        var merged = RemoteNames.GetCurrentBranchSection(repository);
        var mergedNames = merged is null
            ? []
            : configuration.GetAll($"{merged}.merge").Where(e => !string.IsNullOrEmpty(e.Value)).Select(e => new GitPath(e.Value!)).ToList();
        var mergedServer = merged is null ? null : configuration.GetString($"{merged}.remote");
        if ((options.RemoteName ?? remoteName) is null)
        {
            return new FetchSettings(options, name)
            {
                LogName = url,
                Rules = [],
                Tags = options.Tags == GitTagFetchMode.All ? GitTagFetchMode.All : GitTagFetchMode.None,
                Prune = false,
                MergedNames = mergedNames.Count == 0 ? null : mergedNames,
                IsMergedServer = mergedServer == url,
            };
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

        // As Git, only if the rules of the configuration are used.
        var remoteHead = RemoteHead.Read(configuration, name);
        if (rules.Count == 0 || options.Branches is not null)
        {
            remoteHead = null;
        }

        var prunesTags = configuration.GetBoolean($"remote.{name}.prunetags") ?? configuration.GetBoolean("fetch.prunetags") ?? false;
        if (prune && prunesTags && options.Branches is null && options.Tags is null)
        {
            rules.Add(AllTags);
        }

        return new FetchSettings(options, name)
        {
            Rules = rules,
            Tags = tags,
            Prune = prune,
            RemoteHead = remoteHead,
            MergedNames = mergedNames.Count == 0 ? null : mergedNames,
            IsMergedServer = mergedServer == name,
        };
    }

    /// <summary>The local name of a reference of the server, or null if a fetch does not store it.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="remoteName">The name of the server.</param>
    /// <param name="name">The full name on the server.</param>
    /// <exception cref="ArgumentException">The name of the server is invalid.</exception>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static GitPath? GetDestination(GitRepository repository, string remoteName, GitPath name)
    {
        Validate(new GitFetchOptions(), remoteName);
        var texts = repository.Configuration?.GetAll($"remote.{remoteName}.fetch").Select(e => e.Value ?? "").ToList() ?? [];
        if (texts.Count == 0 && repository.Configuration?.GetAll($"remote.{remoteName}.url") is not { Count: > 0 })
        {
            texts.Add($"+refs/heads/*:refs/remotes/{remoteName}/*");
        }

        // A rule that designates an object by its ID says nothing about a branch.
        var rules = texts.Where(t => !Refspec.DesignatesObject(t)).Select(Refspec.Parse).ToList();
        return rules.Exists(r => r.IsNegative && r.Matches(name))
            ? null
            : rules.Where(r => !r.IsNegative).Select(r => r.GetDestination(name)).FirstOrDefault(d => d is not null);
    }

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
