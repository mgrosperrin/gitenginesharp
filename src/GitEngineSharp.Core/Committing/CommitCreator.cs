using GitEngineSharp.Features;
using GitEngineSharp.Objects;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;
using GitEngineSharp.WorkingTree;

namespace GitEngineSharp.Committing;

/// <summary>Creates a commit from the index and moves the current branch to it, like "git commit".</summary>
/// <param name="repository">The repository, which must have a working tree.</param>
/// <param name="disk">Its files.</param>
/// <param name="objects">Its objects.</param>
internal sealed class CommitCreator(GitRepository repository, DiskRepository disk, DiskObjectStore objects)
{
    /// <summary>Creates a commit.</summary>
    /// <param name="message">The message, or null for the one of the operation in progress or of the amended commit.</param>
    /// <param name="options">How to create it.</param>
    /// <param name="cancellationToken">Cancels the operation, before the branch moves.</param>
    /// <exception cref="ArgumentException">The message contains NUL or invalid Unicode.</exception>
    /// <exception cref="GitException">The commit is not possible. The branch has not moved.</exception>
    /// <exception cref="IOException">A file cannot be read or written.</exception>
    /// <exception cref="UnauthorizedAccessException">A file cannot be read or written.</exception>
    public async Task<GitCommit> CreateAsync(string? message, GitCommitOptions options, CancellationToken cancellationToken)
    {
        if (message is not null)
        {
            GitText.PrepareMessage(message, nameof(message));
            GitText.StrictUtf8.GetByteCount(message);
        }

        // As in Git, the index is locked first: another program may be about to finish the same operation.
        using var locked = IndexFile.Create(disk).Lock(cancellationToken);
        var state = new CommitState(disk.Location, repository.HashAlgorithm);
        if (options.Amends && (state.MergeIds.Count > 0 || state.CherryPickId is not null))
        {
            throw new GitException("The last commit cannot be amended during a merge or a cherry-pick.");
        }

        ThrowIfConflict(locked.Index);
        var headId = repository.Head.TargetId;
        var head = headId is { } id ? repository.ReadCommit(id, cancellationToken) : null;
        var amended = options.Amends ? head ?? throw new GitException("There is no commit to amend.") : null;
        var parents = amended is not null ? GetParents(amended)
            : head is null ? []
            : state.MergeIds.Count > 0 ? GetMergeParents(head.Id, state, cancellationToken)
            : [head.Id];
        var trees = locked.Index.WriteTrees(i => objects.FindType(i) is not null, cancellationToken);
        if (!options.AllowsEmpty && state.MergeIds.Count == 0 && amended is not { ParentIds.Count: > 1 })
        {
            var parentTreeId = amended is null ? head?.TreeId
                : parents is [var parent, ..] ? repository.ReadCommit(parent, cancellationToken).TreeId
                : null;
            if (trees.Id == (parentTreeId ?? GitTree.Create([], trees.Id.Algorithm).Id))
            {
                throw new GitException($"The commit would change nothing. To create it anyway, use {nameof(GitCommitOptions)}.{nameof(GitCommitOptions.AllowsEmpty)}.");
            }
        }

        var messages = new CommitMessage(disk.Configuration);
        var original = message ?? (amended is not null ? amended.Message : state.Message)
            ?? throw new GitException("A message is necessary: no operation in progress has prepared one.");
        var text = messages.Clean(original);
        if (messages.IsEmpty(text))
        {
            throw new GitException("The message of the commit is empty.");
        }

        var author = options.Author ?? amended?.Author
            ?? (state.CherryPickId is { } picked ? repository.ReadCommit(picked, cancellationToken).Author : disk.Identities.GetAuthor());
        var committer = options.Committer ?? disk.Identities.GetCommitter(isStrict: true);
        var headers = amended is not null ? ExtraHeaders.Read(amended.Content.Span) : head is null ? [] : ReadMergedTags(state, cancellationToken);
        var commit = Create(trees.Id, parents, author, committer, text, headers);
        foreach (var tree in trees.Trees)
        {
            await objects.WriteAsync(ObjectSource.FromObject(tree), cancellationToken).ConfigureAwait(false);
        }

        await objects.WriteAsync(ObjectSource.FromObject(commit), cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        state.WriteLastMessage(GitText.PrepareMessage(messages.CleanForEditor(original), nameof(message)));
        var kind = head is null ? " (initial)"
            : amended is not null ? " (amend)"
            : state.MergeIds.Count > 0 ? " (merge)"
            : state.CherryPickId is not null ? " (cherry-pick)"
            : "";
        var update = new ReferenceUpdate("HEAD", ReferenceValue.To(commit.Id))
        {
            Expected = ReferenceValue.To(headId ?? ObjectId.Null(repository.HashAlgorithm)),
            Message = $"commit{kind}: {commit.Message[..commit.Message.IndexOf('\n', StringComparison.Ordinal)]}",
        };
        repository.References.Update([update], null, cancellationToken);
        state.Clear();
        try
        {
            // The index stays locked until the end: other programs must not start an operation, such as a merge, in the meantime.
            locked.Commit(CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It would only have learned the IDs of its trees, which makes the next operations faster: it remains right without them.
        }

        return commit;
    }

    private static void ThrowIfConflict(StagingIndex index)
    {
        var conflicts = new HashSet<GitPath>();
        foreach (var entry in index.Entries)
        {
            if (entry.Stage != 0)
            {
                conflicts.Add(entry.Path);
            }
        }

        WorkingTreePaths.ThrowIfAny(conflicts, "The conflicts of these files are not resolved");
    }

    private static GitCommit Create(
        ObjectId treeId, IReadOnlyList<ObjectId> parents, GitIdentity author, GitIdentity committer, string message, byte[] headers)
    {
        try
        {
            var commit = GitCommit.Create(treeId, parents, author, committer, message);
            return headers.Length == 0 ? commit : GitCommit.Parse(ExtraHeaders.Insert(commit.Content.Span, headers), treeId.Algorithm);
        }
        catch (ArgumentException e)
        {
            // The parents or the author come from a malformed commit, or the message from a file.
            throw new GitException($"The commit cannot be created. {e.Message}", e);
        }
    }

    /// <summary>As in Git, a commit after which the history is truncated has no parent: they are not in the repository.</summary>
    private IReadOnlyList<ObjectId> GetParents(GitCommit commit) => objects.Shallow.Contains(commit.Id) ? [] : commit.ParentIds;

    private List<ObjectId> GetMergeParents(ObjectId headId, CommitState state, CancellationToken cancellationToken)
    {
        var parents = state.MergeIds.Select(i => repository.Objects.Peel(i, cancellationToken)).Prepend(headId).Distinct().ToList();
        if (state.ReducesParents)
        {
            // One at a time, so that the last one always remains.
            for (var i = 0; i < parents.Count; i++)
            {
                var parent = parents[i];
                if (parents.Exists(p => p != parent && repository.FindMergeBases(parent, p, cancellationToken).Contains(parent)))
                {
                    parents.RemoveAt(i--);
                }
            }
        }

        return parents;
    }

    private byte[] ReadMergedTags(CommitState state, CancellationToken cancellationToken) =>
        [.. state.MergeIds.Where(i => objects.FindType(i) == GitObjectType.Tag).SelectMany(i => ExtraHeaders.CreateMergeTag(repository.ReadTag(i, cancellationToken).Content.Span))];
}
