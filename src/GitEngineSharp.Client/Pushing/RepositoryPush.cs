using GitEngineSharp.Fetching;
using GitEngineSharp.History;
using GitEngineSharp.Protocol;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Pushing;

/// <summary>Pushes a branch of a repository, with the commits that the server lacks.</summary>
/// <param name="pusher">The connection to the server.</param>
/// <param name="repository">The repository.</param>
/// <param name="name">The full name of the branch in the repository.</param>
/// <param name="remoteName">The full name of the branch on the server.</param>
/// <param name="replacedId">The value that the server must have for its history to be replaced, or null to only add commits.</param>
/// <param name="settings">Under which names the repository stores the branches of the server.</param>
internal sealed class RepositoryPush(
    Pusher pusher, GitRepository repository, GitPath name, GitPath remoteName, ObjectId? replacedId, FetchSettings settings)
{
    /// <exception cref="GitException">The branch does not exist, or an object is missing.</exception>
    public async Task<GitPushResult> RunAsync(CancellationToken cancellationToken)
    {
        if (repository.FindReference(name)?.TargetId is not { } tip)
        {
            throw new GitException($"The branch '{UntrustedText.Neutralize(name.ToString())}' does not exist in the repository.");
        }

        var result = await pusher.UpdateAsync(
            remoteName,
            tip,
            tip.Algorithm,
            (server, current) => Decide(server, current, tip, cancellationToken),
            "The branch has changed during the push.",
            cancellationToken).ConfigureAwait(false);
        return result.Status is GitPushStatus.Updated or GitPushStatus.AlreadyUpToDate
            ? result.WithTrackingFailure(await TrackAsync(tip, cancellationToken).ConfigureAwait(false))
            : result;
    }

    private PushDecision Decide(ReferenceAdvertisement server, ObjectId? current, ObjectId tip, CancellationToken cancellationToken)
    {
        if (replacedId is not null)
        {
            if (current != replacedId)
            {
                return new PushDecision([], "The branch of the server does not designate the commit to replace.");
            }
        }
        else if (current is null)
        {
            ReferenceNameRules.ThrowIfCreationRefused(remoteName, nameof(remoteName));
        }
        else if (!repository.Contains(current.Value))
        {
            return new PushDecision([], "The branch of the server has commits that are not in the repository. Fetch them first.");
        }
        else
        {
            var graph = new CommitGraph(repository.Objects);
            var (old, commit) = (graph.Resolve(current.Value, cancellationToken), graph.Resolve(tip, cancellationToken));
            if (!MergeBaseFinder.Find(graph, old, commit, cancellationToken).Contains(old.Id))
            {
                return new PushDecision([], "The branch of the server has commits that the local branch does not have.");
            }
        }

        // An object that is there without what it needs, for example after an interruption, cannot be used to find what the server has.
        var reachable = new ReachableCommits(repository.Objects, repository.GetReferences().Select(r => r.TargetId).OfType<ObjectId>());
        var known = server.References.Values.Distinct()
            .Where(id => repository.Objects.FindType(id) is GitObjectType.Commit or GitObjectType.Tag)
            .Select(id => repository.Objects.Peel(id, cancellationToken))
            .Where(id => repository.Objects.FindType(id) == GitObjectType.Commit && (repository.Objects.IsComplete || reachable.Contains(id, cancellationToken)))
            .ToHashSet();
        return new PushDecision(new ObjectSelector(repository.Objects).Select(tip, known, cancellationToken));
    }

    /// <summary>Changes the local reference that follows the branch of the server, as Git does.</summary>
    /// <returns>Why this was not possible, or null. The push itself has succeeded.</returns>
    private async ValueTask<string?> TrackAsync(ObjectId id, CancellationToken cancellationToken)
    {
        if (settings.GetDestination(remoteName) is not { } destination)
        {
            return null;
        }

        try
        {
            await repository.ChangeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return "The operation was canceled after the push.";
        }

        try
        {
            var old = repository.References.Read(destination);
            if (old?.Id == id)
            {
                return null;
            }

            var reason = old?.Target is not null ? "The local reference is symbolic."
                : old is null ? new ReferenceNames(repository.GetReferences().Select(r => r.Name), ignoresCase: false).FindConflict(destination)
                : null;
            if (reason is null)
            {
                var update = new ReferenceUpdate(destination, ReferenceValue.To(id)) { FollowsSymbolic = false, Message = "update by push" };
                repository.References.Update([update], null, CancellationToken.None);
            }

            return reason;
        }
        catch (Exception e) when (e is GitException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return e.Message;
        }
        finally
        {
            repository.ChangeLock.Release();
        }
    }
}
