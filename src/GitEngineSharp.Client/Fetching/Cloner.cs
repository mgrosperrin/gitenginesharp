using GitEngineSharp.Protocol;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Fetching;

/// <summary>Creates a repository from the content of a server, with the same references as "git clone".</summary>
internal sealed class Cloner(FetchSession session, FetchSettings settings)
{
    private const string BranchPrefix = "refs/heads/";
    private const string DefaultBranch = "refs/heads/main";

    public async ValueTask<GitRepository> CloneToMemoryAsync(CancellationToken cancellationToken)
    {
        var server = await ServerReferences.ReadAsync(session, settings.GetPrefixes(), cancellationToken).ConfigureAwait(false);
        var repository = new GitRepository(session.Algorithm);
        try
        {
            var references = await ReceiveAsync(repository, server, acceptsLimits: true, cancellationToken).ConfigureAwait(false);
            var values = references.ToDictionary(r => r.Destination, r => ReferenceValue.To(r.Source.Id!.Value));
            var head = FindHead(server) ?? DefaultBranch;
            if (FindRemoteHead(server) is { } remoteHead && values.ContainsKey(remoteHead))
            {
                values[$"refs/remotes/{settings.RemoteName}/HEAD"] = ReferenceValue.To(remoteHead);
            }

            if (IsDetached(server))
            {
                values["HEAD"] = ReferenceValue.To(server.Head!.Id!.Value);
            }
            else
            {
                values["HEAD"] = ReferenceValue.To(head);
                if (server.Find(head) is { } tip)
                {
                    values[head] = ReferenceValue.To(tip.Id!.Value);
                }
            }

            repository.References.Update([.. values.Select(v => new ReferenceUpdate(v.Key, v.Value))], null, cancellationToken);
            return repository;
        }
        catch
        {
            repository.Dispose();
            throw;
        }
    }

    /// <summary>Receives the objects of a new repository, and adds them to it.</summary>
    /// <returns>The references to store: the branches of the server and the tags.</returns>
    private async ValueTask<IReadOnlyCollection<StoredReference>> ReceiveAsync(
        GitRepository repository, ServerReferences server, bool acceptsLimits, CancellationToken cancellationToken)
    {
        var selection = new FetchSelection(settings, server);

        // Git would replace the symbolic reference that has this name.
        GitPath remoteHead = $"refs/remotes/{settings.RemoteName}/HEAD";
        var stored = selection.Stored.Where(s => s.Destination != remoteHead).ToDictionary(s => s.Destination);
        var tags = settings.Tags == GitTagFetchMode.None ? [] : server.All.Where(r => r.Name.Bytes.StartsWith("refs/tags/"u8)).ToList();
        var tips = selection.Tips.ToList();
        if (settings.Branches is null)
        {
            // Like Git, a complete clone takes all the tags.
            tips.AddRange(tags.Except(tips).ToList());
            if (IsDetached(server))
            {
                tips.Add(server.Head!);
            }
        }

        using var objects = new StagedObjects(repository.Objects, []);
        var receiver = new ObjectReceiver(session, objects, [], settings.MaxPackLength);
        var none = new HashSet<ObjectId>();
        await receiver.ReceiveAsync(tips, none, settings.Depth, tags, acceptsLimits, cancellationToken).ConfigureAwait(false);
        tags.RemoveAll(t => objects.FindType(t.PeeledId ?? t.Id!.Value) is null);
        await receiver.ReceiveAsync(tags, none, depth: null, [], acceptsLimits: false, cancellationToken).ConfigureAwait(false);
        foreach (var tag in tags)
        {
            stored.TryAdd(tag.Name, new StoredReference(tag, tag.Name, IsForced: false));
        }

        var names = new ReferenceNames(stored.Keys, ignoresCase: false);
        if (stored.Keys.FirstOrDefault(n => names.FindConflict(n) is not null) is { IsEmpty: false } conflict)
        {
            throw new GitException(
                $"The server has a reference '{UntrustedText.Neutralize(conflict.ToString())}' and others in the directory of the same name, which is impossible in Git.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var addition = await objects.AddToRepositoryAsync(keepsPacks: true, CancellationToken.None).ConfigureAwait(false);
        addition.ApplyShallow();
        return stored.Values;
    }

    /// <summary>Whether the clone must designate a commit instead of a branch.</summary>
    private bool IsDetached(ServerReferences server) =>
        settings.Branches is null && server.Head is { Id: not null, SymbolicTarget: null };

    /// <summary>The current branch of the clone, or null if the server does not say it.</summary>
    private GitPath? FindHead(ServerReferences server) =>
        settings.Branches is [var chosen, ..] ? BranchPrefix + chosen : GetServerBranch(server);

    /// <summary>The local reference of the current branch of the server, or null if there is none.</summary>
    private GitPath? FindRemoteHead(ServerReferences server) => GetServerBranch(server) is { } branch
        ? new GitPath((byte[])[.. new GitPath($"refs/remotes/{settings.RemoteName}/").Bytes, .. branch.Bytes[BranchPrefix.Length..]])
        : default(GitPath?);

    private static GitPath? GetServerBranch(ServerReferences server) =>
        server.Head?.SymbolicTarget is { } target && target.Bytes.StartsWith("refs/heads/"u8) && ReferenceNameRules.IsValid(target.Bytes) ? target : default(GitPath?);
}
