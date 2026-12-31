using GitEngineSharp.Protocol;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Fetching;

/// <summary>
/// Retrieves references and what they need. The repository only changes at the end, once everything was received and checked.
/// </summary>
/// <param name="session">The connection.</param>
/// <param name="repository">The repository.</param>
/// <param name="settings">What to retrieve.</param>
/// <param name="url">The URL of the server, without credentials.</param>
internal sealed class Fetcher(FetchSession session, GitRepository repository, FetchSettings settings, string url)
{
    /// <exception cref="GitException">The server refused, gave an invalid answer or does not have a reference.</exception>
    public async ValueTask<GitFetchResult> RunAsync(CancellationToken cancellationToken)
    {
        if (session.Algorithm != repository.HashAlgorithm)
        {
            throw new GitException($"The server uses {session.Algorithm}, but the repository uses {repository.HashAlgorithm}.");
        }

        var server = await ServerReferences.ReadAsync(session, settings.GetPrefixes(), cancellationToken).ConfigureAwait(false);
        var selection = new FetchSelection(settings, server);

        // Git would update the reference that this one designates.
        GitPath remoteHead = $"refs/remotes/{settings.RemoteName}/HEAD";
        var stored = selection.Stored.Where(s => s.Destination != remoteHead).ToList();
        var checkedOut = repository.Disk is { } disk
            ? CheckedOutBranches.Find(disk, (DiskReferenceStore)repository.References)
            : [];
        if (stored.Find(s => checkedOut.ContainsKey(s.Destination)) is { } used)
        {
            throw new GitException(
                $"The fetch would change the branch '{UntrustedText.Neutralize(used.Destination.ToString())}', which is checked out in '{checkedOut[used.Destination]}'.");
        }

        var localTips = repository.GetReferences().Select(r => r.TargetId).OfType<ObjectId>().ToList();
        using var objects = new StagedObjects(repository.Objects, localTips);
        var receiver = new ObjectReceiver(session, objects, localTips, settings.MaxPackLength);
        var changes = new ReferenceChanges(repository, objects, string.Join(' ', ["fetch", settings.LogName, .. settings.Branches ?? []]));
        var names = selection.Stored.Select(s => s.Destination).ToHashSet();
        var tags = selection.FollowsTags
            ? server.All.Where(r => r.Name.Bytes.StartsWith("refs/tags/"u8) && !changes.Exists(r.Name) && !names.Contains(r.Name)).ToList()
            : [];
        var known = receiver.FindCommon(server, cancellationToken);
        await receiver.ReceiveAsync(selection.Tips, known, settings.Depth, tags, settings.Depth is not null, cancellationToken).ConfigureAwait(false);

        // A server can also send the tags of the commits by itself. The others are requested.
        tags.RemoveAll(t => objects.FindType(t.PeeledId ?? t.Id!.Value) is null);
        await receiver.ReceiveAsync(tags, known, depth: null, [], acceptsLimits: false, cancellationToken).ConfigureAwait(false);

        if (settings is { Prune: true, Branches: null })
        {
            changes.Prune(selection.IsStale, checkedOut);
        }

        foreach (var reference in stored.Concat(tags.Select(t => new StoredReference(t, t.Name, IsForced: false))))
        {
            changes.Store(reference, cancellationToken);
        }

        using var fetchHead = repository.Disk is null
            ? null
            : FetchHead.Prepare(
                repository.Disk, selection.Read.Concat(tags.Select(t => new FetchHeadEntry(t.Name, t.Id!.Value, false))), url, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var addition = await objects.AddToRepositoryAsync(keepsPacks: false, CancellationToken.None).ConfigureAwait(false);
        changes.Apply(addition.ApplyShallow);
        fetchHead?.Commit();
        IReadOnlyList<GitReferenceUpdate> results = settings.RemoteHead?.Update(repository.References, server) is { } head
            ? [.. changes.Results.Append(head).OrderBy(r => r.Name)]
            : changes.Results;
        return new GitFetchResult(results, receiver.ReceivedCount, session.Messages.GetLines());
    }
}
