using GitEngineSharp.Protocol;
using GitEngineSharp.References;
using GitEngineSharp.Remotes;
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
            var serverBranch = FindServerBranch(server, DefaultBranch);
            var (references, addition) = await ReceiveAsync(repository, server, serverBranch, acceptsLimits: true, cancellationToken).ConfigureAwait(false);
            using var protection = addition;
            var values = references.ToDictionary(r => r.Destination, r => ReferenceValue.To(r.Source.Id!.Value));
            var head = ChooseBranch(serverBranch) ?? DefaultBranch;
            if (GetRemoteHead(serverBranch) is { } remoteHead && values.ContainsKey(remoteHead))
            {
                values[$"refs/remotes/{settings.RemoteName}/HEAD"] = ReferenceValue.To(remoteHead);
            }

            if (IsDetached(server, serverBranch))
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

    /// <param name="directory">Where to create the repository.</param>
    /// <param name="options">How to create it.</param>
    /// <param name="environment">What the environment variables say.</param>
    /// <param name="url">The URL of the server, without credentials.</param>
    /// <param name="check">Checks that the new repository, whose configuration can come from a template, allows the clone.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async ValueTask<GitRepository> CloneToDiskAsync(
        NewDirectory directory,
        GitCloneOptions options,
        RepositoryEnvironment environment,
        string url,
        Action<GitRepository> check,
        CancellationToken cancellationToken)
    {
        var server = await ServerReferences.ReadAsync(session, settings.GetPrefixes(), cancellationToken).ConfigureAwait(false);
        if (!options.IsBare && ChooseBranch(FindServerBranch(server, DefaultBranch)) is { } current)
        {
            // Fails before the clone if its name is not valid UTF-8.
            _ = RemoteNames.GetBranchSection(current);
        }

        directory.Create(() => RepositoryCreator.Create(directory.FullPath, options.IsBare, null, session.Algorithm, environment));
        var repository = GitRepository.Open(directory.FullPath, options.RepositoryOptions, environment);
        try
        {
            check(repository);
            var configuration = repository.Configuration!;
            WriteRemote(configuration, options.IsBare, url);
            var acceptsLimits = settings.Depth is not null || configuration.GetBoolean("clone.rejectShallow") != true;
            var serverBranch = FindServerBranch(server, $"{BranchPrefix}{configuration.GetString("init.defaultBranch") ?? "master"}");
            var (stored, addition) = await ReceiveAsync(repository, server, serverBranch, acceptsLimits, cancellationToken).ConfigureAwait(false);
            using var protection = addition;
            var references = (DiskReferenceStore)repository.References;
            references.CreatePacked(stored.Select(s => (s.Destination, s.Source.Id!.Value, GetPeeled(repository, s.Source.Id.Value, cancellationToken))));

            var updates = new List<ReferenceUpdate>();
            var message = $"clone: from {url}";
            if (IsDetached(server, serverBranch))
            {
                updates.Add(new ReferenceUpdate("HEAD", ReferenceValue.To(server.Head!.Id!.Value)) { FollowsSymbolic = false, Message = message });
            }
            else
            {
                if (ChooseBranch(serverBranch) is { } branch)
                {
                    references.Update([new ReferenceUpdate("HEAD", ReferenceValue.To(branch))], CancellationToken.None);
                }

                // If the server does not say what its current branch is, it can nevertheless have one of the default name.
                var head = references.Read("HEAD")!.Value.Target!.Value;
                var tip = server.Find(head);
                if (!options.IsBare)
                {
                    if (tip is not null)
                    {
                        updates.Add(new ReferenceUpdate(head, ReferenceValue.To(tip.Id!.Value)) { Message = message });
                    }

                    WriteBranch(configuration, head);
                }
            }

            if (!options.IsBare && GetRemoteHead(serverBranch) is { } remoteHead && stored.Any(s => s.Destination == remoteHead))
            {
                updates.Add(new ReferenceUpdate($"refs/remotes/{settings.RemoteName}/HEAD", ReferenceValue.To(remoteHead)) { Message = message });
            }

            references.Update(updates, CancellationToken.None);
            if (!options.IsBare && !options.WithoutFiles)
            {
                await Task.Run(() => repository.WriteFirstFiles(options.OnWarning, cancellationToken), cancellationToken).ConfigureAwait(false);
            }

            return repository;
        }
        catch
        {
            repository.Dispose();
            throw;
        }
    }

    private static ObjectId? GetPeeled(GitRepository repository, ObjectId id, CancellationToken cancellationToken) =>
        repository.Objects.FindType(id) == GitObjectType.Tag ? repository.Objects.Peel(id, cancellationToken) : null;

    /// <summary>Remembers the server and what to fetch from it.</summary>
    private void WriteRemote(GitConfiguration configuration, bool isBare, string url)
    {
        var section = $"remote.{settings.RemoteName}";
        configuration.Set($"{section}.url", url);
        if (settings.Tags == GitTagFetchMode.None)
        {
            configuration.Set($"{section}.tagOpt", "--no-tags");
        }

        foreach (var branch in isBare ? [] : settings.Branches ?? ["*"])
        {
            configuration.Add($"{section}.fetch", $"+{BranchPrefix}{branch}:refs/remotes/{settings.RemoteName}/{branch}");
        }
    }

    /// <summary>Remembers from which branch of the server the current one comes.</summary>
    private void WriteBranch(GitConfiguration configuration, GitPath name)
    {
        var section = RemoteNames.GetBranchSection(name);
        configuration.Set($"{section}.remote", settings.RemoteName);
        configuration.Set($"{section}.merge", name.ToString());
        if (configuration.GetString("branch.autoSetupRebase") is "always" or "remote")
        {
            configuration.Set($"{section}.rebase", "true");
        }
    }

    /// <summary>Receives the objects of a new repository, and adds them to it.</summary>
    /// <returns>
    /// The references to store, which are the branches of the server and the tags, and what protects their objects until then.
    /// </returns>
    private async ValueTask<(IReadOnlyCollection<StoredReference> References, IObjectAddition Addition)> ReceiveAsync(
        GitRepository repository, ServerReferences server, GitPath? serverBranch, bool acceptsLimits, CancellationToken cancellationToken)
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
            if (IsDetached(server, serverBranch))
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
        var addition = await objects.AddToRepositoryAsync(keepsPacks: true, CancellationToken.None).ConfigureAwait(false);
        try
        {
            addition.ApplyShallow();
            return (stored.Values, addition);
        }
        catch
        {
            addition.Dispose();
            throw;
        }
    }

    /// <summary>Whether the clone must designate a commit instead of a branch.</summary>
    private bool IsDetached(ServerReferences server, GitPath? serverBranch) =>
        settings.Branches is null && serverBranch is null && server.Head is { Id: not null };

    /// <summary>The current branch of the clone, or null if nothing tells it.</summary>
    private GitPath? ChooseBranch(GitPath? serverBranch) => settings.Branches is [var chosen, ..] ? BranchPrefix + chosen : serverBranch;

    /// <summary>The local reference of the current branch of the server, or null if it is unknown.</summary>
    private GitPath? GetRemoteHead(GitPath? serverBranch) => serverBranch is { } branch
        ? new GitPath((byte[])[.. new GitPath($"refs/remotes/{settings.RemoteName}/").Bytes, .. branch.Bytes[BranchPrefix.Length..]])
        : default(GitPath?);

    /// <summary>
    /// Finds the current branch of a server, or null if it is unknown. As Git, if the server only gives a commit, prefers a branch that
    /// designates it.
    /// </summary>
    private static GitPath? FindServerBranch(ServerReferences server, GitPath defaultBranch)
    {
        if (server.Head?.SymbolicTarget is { } target)
        {
            return target.Bytes.StartsWith("refs/heads/"u8) && ReferenceNameRules.IsValid(target.Bytes) ? target : default(GitPath?);
        }

        var candidates = server.Head?.Id is { } id
            ? server.All.Where(r => r.Id == id && r.Name.Bytes.StartsWith("refs/heads/"u8)).Select(r => r.Name).ToList()
            : [];
        return candidates.Contains(defaultBranch) ? defaultBranch
            : candidates.Contains("refs/heads/master") ? "refs/heads/master"
            : candidates.Count > 0 ? candidates[0]
            : default(GitPath?);
    }
}
