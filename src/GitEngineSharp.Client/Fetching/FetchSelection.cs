using GitEngineSharp.Configuration;
using GitEngineSharp.Protocol;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Fetching;

/// <summary>A reference of the server to store in the repository.</summary>
/// <param name="Source">The reference of the server.</param>
/// <param name="Destination">The local name.</param>
/// <param name="IsForced">Whether the new value can lose commits of the old one.</param>
internal sealed record StoredReference(RemoteReference Source, GitPath Destination, bool IsForced);

/// <summary>Chooses the references to retrieve from those of a server, with the same rules as "git fetch".</summary>
internal sealed class FetchSelection
{
    private readonly FetchSettings _settings;
    private readonly ServerReferences _server;
    private readonly List<(RemoteReference Reference, bool IsForMerge)> _read = [];
    private readonly Dictionary<GitPath, StoredReference> _stored = [];

    /// <exception cref="GitException">The server lacks a reference, or two of them would have the same local name.</exception>
    public FetchSelection(FetchSettings settings, ServerReferences server)
    {
        (_settings, _server) = (settings, server);
        if (settings.Branches is { } branches)
        {
            foreach (var branch in branches.Select(server.GetBranch))
            {
                _read.Add((branch, true));
                foreach (var rule in IsExcluded(branch.Name) ? [] : settings.Rules.Where(r => !r.IsNegative && r.Matches(branch.Name)))
                {
                    Store(branch, rule);
                }
            }
        }
        else
        {
            Apply(settings.Rules);
            SelectMerged();
        }

        if (settings.Tags == GitTagFetchMode.All)
        {
            Apply([FetchSettings.AllTags]);
        }
    }

    /// <summary>What the file "FETCH_HEAD" must contain, except tags that are only followed.</summary>
    public IEnumerable<FetchHeadEntry> Read => _read.Select(r => new FetchHeadEntry(r.Reference.Name, r.Reference.Id!.Value, r.IsForMerge));

    /// <summary>The references to store.</summary>
    public IReadOnlyCollection<StoredReference> Stored => _stored.Values;

    /// <summary>All the references to retrieve, stored or not.</summary>
    public IReadOnlyCollection<RemoteReference> Tips => [.. _read.Select(r => r.Reference).Concat(_stored.Values.Select(s => s.Source)).Distinct()];

    /// <summary>Whether to also store the tags of the commits that are retrieved.</summary>
    public bool FollowsTags => _settings.Tags == GitTagFetchMode.Following
        && (_settings.Branches is not null || _settings.Rules.Any(r => r.Destination is not null));

    /// <summary>Whether a local reference comes from a reference of the server that no longer exists.</summary>
    public bool IsStale(GitPath name)
    {
        var sources = _settings.Rules.Where(r => !r.IsNegative).Select(r => r.GetSource(name)).OfType<GitPath>().ToList();
        return sources.Count > 0 && sources.TrueForAll(s => !IsExcluded(s) && _server.FindShort(s) is null);
    }

    private bool IsExcluded(GitPath name) => _settings.Rules.Any(r => r.IsNegative && r.Matches(name));

    private void Apply(IReadOnlyList<Refspec> rules)
    {
        foreach (var rule in rules.Where(r => !r.IsNegative))
        {
            var references = rule.IsPattern
                ? _server.All.Where(r => rule.Matches(r.Name))
                : [_server.FindShort(rule.Source)
                    ?? throw new GitException($"The reference '{UntrustedText.Neutralize(rule.Source.ToString())}' does not exist on the server.")];
            foreach (var reference in references.Where(r => !IsExcluded(r.Name)))
            {
                if (rule.Destination is null || Store(reference, rule))
                {
                    _read.Add((reference, false));
                }
            }
        }
    }

    /// <summary>Selects what "git pull" would merge.</summary>
    private void SelectMerged()
    {
        if (_settings.Rules.Count == 0 && !(_settings.MergedNames is not null && _settings.IsMergedServer))
        {
            _read.Add((_server.Head is { Id: not null } head ? head : throw new GitException("The current branch of the server does not exist."), true));
            return;
        }

        if (_settings.MergedNames is not { } names)
        {
            if (_settings.Rules[0] is { IsPattern: false, IsNegative: false } && _read.Count > 0)
            {
                _read[0] = (_read[0].Reference, true);
            }

            return;
        }

        if (!_settings.IsMergedServer)
        {
            return;
        }

        foreach (var name in names)
        {
            var fullNames = Refspec.GetFullNames(name).ToList();
            var index = _read.FindIndex(r => fullNames.Contains(r.Reference.Name));
            if (index >= 0)
            {
                _read[index] = (_read[index].Reference, true);
            }
            else if (_server.FindShort(name) is { } reference && !IsExcluded(reference.Name))
            {
                _read.Add((reference, true));
            }
        }
    }

    /// <returns>False if the same rule was already applied.</returns>
    private bool Store(RemoteReference reference, Refspec rule)
    {
        var destination = rule.IsPattern ? rule.GetDestination(reference.Name)!.Value : rule.Destination!.Value;
        if (_stored.TryAdd(destination, new StoredReference(reference, destination, rule.IsForced)))
        {
            return true;
        }

        return _stored[destination].Source == reference
            ? false
            : throw new GitException(
                $"'{Show(_stored[destination].Source.Name)}' and '{Show(reference.Name)}' of the server would both be stored in '{Show(destination)}'.");
    }

    private static string Show(GitPath name) => UntrustedText.Neutralize(name.ToString());
}
