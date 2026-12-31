using GitEngineSharp.Packs;
using GitEngineSharp.Protocol;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Fetching;

/// <summary>
/// Retrieves references and what they need. The repository only changes at the end, once everything was received and checked.
/// </summary>
internal sealed class Fetcher(FetchSession session, GitRepository repository, GitFetchOptions options, bool isClone)
{
    private const string BranchPrefix = "refs/heads/";
    private const string TagPrefix = "refs/tags/";
    private const string DefaultBranch = "refs/heads/main";

    // As Git over HTTP: more and more commits per request, and a request ends when nothing new is common for a while.
    private const int FirstHaveCount = 16;
    private const int MaxHaveCount = 16 * 1024;
    private const int MaxUselessHaveCount = 256;

    private readonly MemoryObjectStore _objects = (MemoryObjectStore)repository.Objects;
    private readonly MemoryReferenceStore _references = (MemoryReferenceStore)repository.References;
    private readonly GitPath _remotePrefix = $"refs/remotes/{options.RemoteName}/";
    private readonly PackLimits _limits = PackLimits.Default with { MaxPackLength = options.MaxPackLength };
    private int _receivedCount;

    /// <exception cref="ArgumentException">An option is invalid.</exception>
    public static void Validate(GitFetchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options.RemoteName);
        if (!ReferenceNameRules.IsValid(new GitPath($"refs/remotes/{options.RemoteName}/HEAD").Bytes))
        {
            throw new ArgumentException("The name of the server is invalid.", nameof(options));
        }

        if (options.Branches is { } branches
            && (branches.Count == 0 || branches.Any(b => b is null || !ReferenceNameRules.IsValid(new GitPath(BranchPrefix + b).Bytes))))
        {
            throw new ArgumentException("There is no branch, or the name of a branch is invalid.", nameof(options));
        }

        if (options.Depth <= 0 || options.MaxPackLength <= 0 || !Enum.IsDefined(options.Tags))
        {
            throw new ArgumentException("The depth, the maximum length or the tag mode is invalid.", nameof(options));
        }
    }

    /// <exception cref="GitException">The server refused, gave an invalid answer or does not have a branch.</exception>
    public async ValueTask<GitFetchResult> RunAsync(CancellationToken cancellationToken)
    {
        if (session.Algorithm != repository.HashAlgorithm)
        {
            throw new GitException($"The server uses {session.Algorithm}, but the repository uses {repository.HashAlgorithm}.");
        }

        var server = await ListAsync(cancellationToken).ConfigureAwait(false);
        var branches = SelectBranches(server);
        var head = isClone ? server.GetValueOrDefault("HEAD") : null;
        var tags = options.Tags == GitTagFetchMode.None
            ? []
            : server.Values.Where(r => r.Name.Bytes.StartsWith("refs/tags/"u8)).ToList();

        // Like Git, a complete clone takes all the tags.
        var takesAllTags = options.Tags == GitTagFetchMode.All || (isClone && options.Branches is null);
        var tips = branches.Concat(takesAllTags ? tags : []).ToList();
        if (head is { Id: not null, SymbolicTarget: null } && options.Branches is null)
        {
            tips.Add(head);
        }

        var known = server.Values.Where(r => r.Id is { } id && repository.Contains(id)).Select(r => r.Id!.Value).ToHashSet();
        var shallow = _objects.Shallow;
        var received = await ReceiveAsync(tips, known, options.Depth, tags, cancellationToken).ConfigureAwait(false);
        if (!takesAllTags)
        {
            // A server can also send the tags of the commits by itself. The others are requested.
            tags.RemoveAll(t => _references.Values.ContainsKey(t.Name) || !repository.Contains(t.PeeledId ?? t.Id!.Value));
            try
            {
                await ReceiveAsync(tags, known, depth: null, [], cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _objects.Remove(received, shallow);
                throw;
            }
        }

        var updates = UpdateReferences(branches, tags, server, head);
        return new GitFetchResult(updates, _receivedCount, session.Messages.GetLines());
    }

    /// <summary>The references of the server that can be of use, with a valid name.</summary>
    private async ValueTask<Dictionary<GitPath, RemoteReference>> ListAsync(CancellationToken cancellationToken)
    {
        List<GitPath> prefixes = ["HEAD", .. options.Branches is { } names ? names.Select(n => new GitPath(BranchPrefix + n)) : [BranchPrefix]];
        if (options.Tags != GitTagFetchMode.None)
        {
            prefixes.Add(TagPrefix);
        }

        // Git also ignores the names that it would not accept.
        var references = await session.ListReferencesAsync(prefixes, cancellationToken).ConfigureAwait(false);
        return references
            .Where(r => r.Name == "HEAD" || (r.Id is not null && ReferenceNameRules.IsValid(r.Name.Bytes)))
            .ToDictionary(r => r.Name);
    }

    private List<RemoteReference> SelectBranches(Dictionary<GitPath, RemoteReference> server)
    {
        if (options.Branches is not { } names)
        {
            return [.. server.Values.Where(r => r.Name.Bytes.StartsWith("refs/heads/"u8))];
        }

        return [.. names.Distinct().Select(n => server.GetValueOrDefault(BranchPrefix + n)
            ?? throw new GitException($"The branch '{n}' does not exist on the server."))];
    }

    /// <summary>Requests what is missing, checks it, then adds it to the repository.</summary>
    /// <param name="tips">What must be there at the end.</param>
    /// <param name="known">What both the server and the repository have.</param>
    /// <param name="depth">The depth of the history, or null to keep the current limits.</param>
    /// <param name="tags">Tags that are welcome if the server sends them by itself.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The objects that were added.</returns>
    private async ValueTask<IReadOnlySet<ObjectId>> ReceiveAsync(
        IReadOnlyCollection<RemoteReference> tips,
        IReadOnlySet<ObjectId> known,
        int? depth,
        List<RemoteReference> tags,
        CancellationToken cancellationToken)
    {
        if (tips.Any(t => IsBranch(t) && _objects.FindType(t.Id!.Value) is not (null or GitObjectType.Commit)))
        {
            throw new GitInvalidDataException("A branch of the server does not designate a commit.");
        }

        // With a depth, even what is already there can need more history.
        var wants = tips.Select(t => t.Id!.Value).Where(id => depth is not null || !repository.Contains(id)).ToHashSet();
        if (wants.Count == 0)
        {
            return new HashSet<ObjectId>();
        }

        var response = await NegotiateAsync(
            new FetchRequest { Wants = wants, Depth = depth, Shallow = _objects.Shallow, IncludesTags = tags.Count > 0 },
            known,
            cancellationToken).ConfigureAwait(false);
        var pack = await _objects.ReceiveAsync(response.Pack!, _limits, cancellationToken).ConfigureAwait(false);
        try
        {
            return Accept(tips, tags, response, pack, acceptsLimits: isClone || depth is not null, cancellationToken);
        }
        catch
        {
            pack.Dispose();
            throw;
        }
    }

    private IReadOnlySet<ObjectId> Accept(
        IReadOnlyCollection<RemoteReference> tips,
        List<RemoteReference> tags,
        FetchResponse response,
        ReceivedPack pack,
        bool acceptsLimits,
        CancellationToken cancellationToken)
    {
        // The server can mention commits that it does not send.
        var limits = response.Shallow.Where(id => pack.Entries.ContainsKey(id) || repository.Contains(id)).ToList();
        if (!acceptsLimits && limits.Any(id => !repository.Contains(id)))
        {
            throw new GitException(
                "The history of the server is itself truncated. Set a depth to accept that the history of the repository is truncated too.");
        }

        var shallow = _objects.Shallow.ToHashSet();
        shallow.ExceptWith(response.Unshallow);
        if (acceptsLimits)
        {
            shallow.UnionWith(limits);
        }

        var checker = new ConnectivityChecker(_objects, pack, shallow);
        foreach (var tip in tips)
        {
            checker.Add(tip.Id!.Value, IsBranch(tip) ? GitObjectType.Commit : GitObjectType.None);
        }

        foreach (var tag in tags.Where(t => pack.Entries.ContainsKey(t.Id!.Value)))
        {
            checker.Add(tag.Id!.Value, GitObjectType.None);
        }

        foreach (var id in response.Unshallow)
        {
            checker.AddParents(id, cancellationToken);
        }

        checker.Check(cancellationToken);
        _objects.Add(pack, checker.Found, shallow);
        _receivedCount += checker.Found.Count;
        return checker.Found;
    }

    /// <summary>Finds out what is common with the server, so that it sends nothing else than what is missing.</summary>
    /// <returns>The response with the pack.</returns>
    private async ValueTask<FetchResponse> NegotiateAsync(
        FetchRequest request, IReadOnlySet<ObjectId> known, CancellationToken cancellationToken)
    {
        if (!session.CanNegotiate)
        {
            return await session.FetchAsync(request with { IsDone = true }, cancellationToken).ConfigureAwait(false);
        }

        var selector = new HaveSelector(_objects);

        // What is known to be common has no privilege: announced first, an old tag would be enough for the server to stop looking for
        // more recent commits, and it would send all that comes after this tag.
        foreach (var id in repository.GetReferences().Select(r => r.TargetId).OfType<ObjectId>().Concat(known))
        {
            selector.AddTip(id, cancellationToken);
        }

        // Servers keep nothing between two requests: what is common is repeated.
        var common = new HashSet<ObjectId>();
        var useless = 0;
        var isReady = false;
        for (var count = FirstHaveCount; ; count = Math.Min(2 * count, MaxHaveCount))
        {
            var haves = isReady || (common.Count > 0 && useless >= MaxUselessHaveCount) ? [] : selector.Take(count, cancellationToken);
            var response = await session.FetchAsync(
                request with { Haves = [.. common.Union(haves)], IsDone = haves.Count == 0 }, cancellationToken).ConfigureAwait(false);
            if (response.Pack is not null)
            {
                return response;
            }

            useless += haves.Count;
            foreach (var id in response.Common.Where(common.Add))
            {
                selector.MarkCommon(id, cancellationToken);
                useless = 0;
            }

            isReady = response.IsReady;
        }
    }

    private List<GitReferenceUpdate> UpdateReferences(
        List<RemoteReference> branches, List<RemoteReference> tags, Dictionary<GitPath, RemoteReference> server, RemoteReference? head)
    {
        var values = new Dictionary<GitPath, ReferenceValue>(_references.Values);
        var updates = new List<GitReferenceUpdate>();
        GitPath remoteHead = $"{_remotePrefix}HEAD";
        if (options is { Prune: true, Branches: null })
        {
            foreach (var (name, value) in values.Where(v => v.Key.Bytes.StartsWith(_remotePrefix.Bytes) && v.Value.Id is not null).ToList())
            {
                if (!server.ContainsKey(Join("refs/heads/"u8, name.Bytes[_remotePrefix.Bytes.Length..])))
                {
                    values.Remove(name);
                    updates.Add(new GitReferenceUpdate(name, value.Id, null, GitReferenceUpdateStatus.Deleted));
                }
            }
        }

        // Git stores references in files: a name cannot also be a directory.
        var directories = values.Keys.SelectMany(GetDirectories).ToHashSet();
        foreach (var branch in branches)
        {
            var name = Join(_remotePrefix.Bytes, branch.Name.Bytes[BranchPrefix.Length..]);
            if (name != remoteHead)
            {
                Update(name, branch.Id!.Value, canReplace: true);
            }
        }

        foreach (var tag in tags)
        {
            Update(tag.Name, tag.Id!.Value, canReplace: false);
        }

        SetHeads(values, server, head, remoteHead);
        _references.Values = values;
        updates.Sort((x, y) => x.Name.CompareTo(y.Name));
        return updates;

        void Update(GitPath name, ObjectId id, bool canReplace)
        {
            ObjectId? old = values.TryGetValue(name, out var value) ? value.Id : null;
            if (old == id)
            {
                return;
            }

            var reason = old is not null && !canReplace ? "The tag already exists with another value."
                : directories.Contains(name) || GetDirectories(name).Any(values.ContainsKey) ? "The name conflicts with that of another reference."
                : null;
            if (reason is null)
            {
                values[name] = ReferenceValue.To(id);
                directories.UnionWith(GetDirectories(name));
            }

            updates.Add(new GitReferenceUpdate(
                name,
                old,
                id,
                reason is not null ? GitReferenceUpdateStatus.Rejected
                    : old is null ? GitReferenceUpdateStatus.Created
                    : GitReferenceUpdateStatus.Updated,
                reason));
        }
    }

    /// <summary>Gives a clone the same current branch as Git would.</summary>
    private void SetHeads(
        Dictionary<GitPath, ReferenceValue> values, Dictionary<GitPath, RemoteReference> server, RemoteReference? head, GitPath remoteHead)
    {
        if (!isClone)
        {
            return;
        }

        var target = head?.SymbolicTarget is { } symbolic && symbolic.Bytes.StartsWith("refs/heads/"u8) && ReferenceNameRules.IsValid(symbolic.Bytes)
            ? symbolic
            : default(GitPath?);
        if (target is { } branch
            && Join(_remotePrefix.Bytes, branch.Bytes[BranchPrefix.Length..]) is var tracking
            && values.ContainsKey(tracking))
        {
            values[remoteHead] = ReferenceValue.To(tracking);
        }

        if (options.Branches?.First() is { } chosen)
        {
            target = BranchPrefix + chosen;
        }

        if (target is null && head?.Id is { } detached)
        {
            values["HEAD"] = ReferenceValue.To(detached);
            return;
        }

        target ??= DefaultBranch;
        values["HEAD"] = ReferenceValue.To(target.Value);
        if (server.TryGetValue(target.Value, out var tip))
        {
            values[target.Value] = ReferenceValue.To(tip.Id!.Value);
        }
    }

    /// <summary>Whether the reference must designate a commit. "HEAD" must too.</summary>
    private static bool IsBranch(RemoteReference reference) => !reference.Name.Bytes.StartsWith("refs/tags/"u8);

    private static GitPath Join(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> name) => new((byte[])[.. prefix, .. name]);

    /// <summary>"refs" and "refs/heads" for "refs/heads/main".</summary>
    private static IEnumerable<GitPath> GetDirectories(GitPath name)
    {
        for (var i = 0; i < name.Bytes.Length; i++)
        {
            if (name.Bytes[i] == '/')
            {
                yield return new GitPath(name.Bytes[..i].ToArray());
            }
        }
    }
}
