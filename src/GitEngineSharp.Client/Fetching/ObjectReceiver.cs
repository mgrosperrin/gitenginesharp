using GitEngineSharp.Protocol;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Fetching;

/// <summary>Requests the objects that a repository lacks, and checks them. The repository does not change.</summary>
/// <param name="session">The connection.</param>
/// <param name="objects">The objects of the repository, to which those of the server are added.</param>
/// <param name="localTips">What the references of the repository designate.</param>
/// <param name="maxPackLength">The largest pack to accept, in bytes.</param>
internal sealed class ObjectReceiver(
    FetchSession session, StagedObjects objects, IReadOnlyCollection<ObjectId> localTips, long maxPackLength)
{
    // As Git over HTTP: more and more commits per request, and a request ends when nothing new is common for a while.
    private const int FirstHaveCount = 16;
    private const int MaxHaveCount = 16 * 1024;
    private const int MaxUselessHaveCount = 256;

    /// <summary>The number of objects that were received and needed.</summary>
    public int ReceivedCount { get; private set; }

    /// <summary>What both the server and the repository have.</summary>
    /// <param name="server">The references of the server.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public IReadOnlySet<ObjectId> FindCommon(ServerReferences server, CancellationToken cancellationToken) =>
        server.All.Select(r => r.PeeledId ?? r.Id!.Value).Where(id => objects.IsTrusted(id, cancellationToken)).ToHashSet();

    /// <summary>Requests what is missing, checks it, then adds it.</summary>
    /// <param name="tips">What must be there at the end.</param>
    /// <param name="known">What both the server and the repository have.</param>
    /// <param name="depth">The depth of the history, or null to keep the current limits.</param>
    /// <param name="tags">Tags that are welcome if the server sends them by itself.</param>
    /// <param name="acceptsLimits">Whether the history can be truncated because that of the server is.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async ValueTask ReceiveAsync(
        IReadOnlyCollection<RemoteReference> tips,
        IReadOnlySet<ObjectId> known,
        int? depth,
        IReadOnlyCollection<RemoteReference> tags,
        bool acceptsLimits,
        CancellationToken cancellationToken)
    {
        if (tips.Any(t => MustBeCommit(t) && objects.FindType(t.Id!.Value) is not (null or GitObjectType.Commit)))
        {
            throw new GitInvalidDataException("A branch of the server does not designate a commit.");
        }

        // With a depth, even what is already there can need more history.
        var wants = tips.Select(t => t.Id!.Value).Distinct().Where(id => depth is not null || !objects.IsComplete(id, cancellationToken)).ToHashSet();
        if (wants.Count == 0)
        {
            return;
        }

        var response = await NegotiateAsync(
            new FetchRequest { Wants = wants, Depth = depth, Shallow = objects.Shallow, IncludesTags = tags.Count > 0 },
            known,
            cancellationToken).ConfigureAwait(false);
        var pack = await objects.ReceiveAsync(response.Pack!, maxPackLength, cancellationToken).ConfigureAwait(false);
        try
        {
            Accept(tips, tags, response, pack, acceptsLimits, cancellationToken);
        }
        catch
        {
            pack.Dispose();
            throw;
        }
    }

    private void Accept(
        IReadOnlyCollection<RemoteReference> tips,
        IReadOnlyCollection<RemoteReference> tags,
        FetchResponse response,
        IReceivedPack pack,
        bool acceptsLimits,
        CancellationToken cancellationToken)
    {
        // The server can mention commits that it does not send.
        var entries = pack.Content.Entries;
        var limits = response.Shallow.Where(id => entries.ContainsKey(id) || objects.FindType(id) is not null).ToList();
        if (!acceptsLimits && limits.Any(id => objects.FindType(id) is null))
        {
            throw new GitException(
                "The history of the server is itself truncated. Set a depth to accept that the history of the repository is truncated too.");
        }

        var shallow = objects.Shallow.ToHashSet();
        shallow.ExceptWith(response.Unshallow);
        if (acceptsLimits)
        {
            shallow.UnionWith(limits);
        }

        var checker = objects.CreateChecker(pack.Content, shallow, cancellationToken);
        foreach (var tip in tips)
        {
            checker.Add(tip.Id!.Value, MustBeCommit(tip) ? GitObjectType.Commit : GitObjectType.None);
        }

        foreach (var tag in tags.Where(t => entries.ContainsKey(t.Id!.Value)))
        {
            checker.Add(tag.Id!.Value, GitObjectType.None);
        }

        foreach (var id in response.Unshallow)
        {
            checker.AddParents(id, cancellationToken);
        }

        checker.Check(cancellationToken);
        objects.Accept(pack, checker.Found, shallow);
        ReceivedCount += checker.Found.Count;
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

        var selector = new HaveSelector(objects);

        // What is known to be common has no privilege: announced first, an old tag would be enough for the server to stop looking for
        // more recent commits, and it would send all that comes after this tag.
        foreach (var id in localTips.Concat(known))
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

    private static bool MustBeCommit(RemoteReference reference) => reference.Name == "HEAD" || reference.Name.Bytes.StartsWith("refs/heads/"u8);
}
