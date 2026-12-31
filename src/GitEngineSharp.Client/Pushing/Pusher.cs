using System.Net;
using GitEngineSharp.Objects;
using GitEngineSharp.Protocol;
using GitEngineSharp.References;
using GitEngineSharp.Remotes;

namespace GitEngineSharp.Pushing;

/// <summary>What to do with a push once the state of the server is known.</summary>
/// <param name="Objects">What the server lacks.</param>
/// <param name="Refusal">Why nothing must be sent, or null.</param>
internal sealed record PushDecision(IReadOnlyCollection<ObjectSource> Objects, string? Refusal = null);

/// <summary>Changes the references of a server.</summary>
internal sealed class Pusher(RemoteEndpoint endpoint)
{
    /// <summary>Changes a reference of the server, only if it has the expected value.</summary>
    /// <param name="name">The full name of the reference.</param>
    /// <param name="expected">The value that it must have, or null if it must not exist.</param>
    /// <param name="wanted">The new value, or null to delete the reference.</param>
    /// <param name="objects">What the server lacks.</param>
    /// <param name="movedReason">What to say if the reference has another value than expected.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public Task<GitPushResult> UpdateAsync(
        GitPath name,
        ObjectId? expected,
        ObjectId? wanted,
        IReadOnlyCollection<ObjectSource> objects,
        string movedReason,
        CancellationToken cancellationToken)
    {
        if (expected is null)
        {
            ReferenceNameRules.ThrowIfCreationRefused(name, nameof(name));
        }

        return UpdateAsync(
            name,
            wanted,
            (wanted ?? expected)!.Value.Algorithm,
            (_, current) => current == expected ? new PushDecision(objects) : new PushDecision([], movedReason),
            movedReason,
            cancellationToken);
    }

    /// <summary>Changes a reference of the server, if what the server contains allows it.</summary>
    /// <param name="name">The full name of the reference.</param>
    /// <param name="wanted">The new value, or null to delete the reference.</param>
    /// <param name="algorithm">The hash algorithm of the IDs.</param>
    /// <param name="decide">Decides what to send, from the references of the server and the current value of this one.</param>
    /// <param name="movedReason">What to say if the reference changes during the operation.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<GitPushResult> UpdateAsync(
        GitPath name,
        ObjectId? wanted,
        GitHashAlgorithm algorithm,
        Func<ReferenceAdvertisement, ObjectId?, PushDecision> decide,
        string movedReason,
        CancellationToken cancellationToken)
    {
        await using var connection = await endpoint.Transport.ConnectAsync(GitService.ReceivePack, cancellationToken).ConfigureAwait(false);
        var server = await ReadAdvertisementAsync(connection, cancellationToken).ConfigureAwait(false);
        if (algorithm != server.Algorithm)
        {
            throw new GitException($"The server uses {server.Algorithm}, but not the ID that was given.");
        }

        var current = GetCurrentId(server, name);
        if (current == wanted)
        {
            return new GitPushResult(GitPushStatus.AlreadyUpToDate, current);
        }

        var decision = decide(server, current);
        if (decision.Refusal is { } refusal)
        {
            return new GitPushResult(GitPushStatus.ReferenceMoved, current, refusal);
        }

        var none = ObjectId.Null(server.Algorithm);
        var command = new PushCommand(name, current ?? none, wanted ?? none);
        var request = PushRequest.Create(server, [command], decision.Objects);
        var messages = new ServerMessages();
        GitPushResult result;
        try
        {
            var response = await connection.ExchangeAsync(request.WriteAsync, cancellationToken).ConfigureAwait(false);
            var report = await PushReport.ReadAsync(response, request, messages, cancellationToken).ConfigureAwait(false);
            result = CreateResult(report, command, messages);
        }
        catch (Exception e) when (request.MayBeApplied && !IsRefusal(e))
        {
            throw new GitPushOutcomeUnknownException(endpoint.Credentials?.IsShownBy(e) == true ? endpoint.Credentials.Redact(e) : e);
        }

        return result.Status == GitPushStatus.Rejected
            ? await ExplainRejectionAsync(result, name, current, wanted, movedReason, cancellationToken).ConfigureAwait(false)
            : result;
    }

    /// <summary>
    /// Finds out whether the push was refused because someone else changed the reference at the same moment. The reason that
    /// the server gives does not tell: its text varies.
    /// </summary>
    private async ValueTask<GitPushResult> ExplainRejectionAsync(
        GitPushResult result, GitPath name, ObjectId? expected, ObjectId? wanted, string movedReason, CancellationToken cancellationToken)
    {
        try
        {
            var (current, _) = await ReadReferenceAsync(name, cancellationToken).ConfigureAwait(false);
            return current == expected ? result
                : current == wanted ? new GitPushResult(GitPushStatus.AlreadyUpToDate, current, null, result.ServerMessages)
                : new GitPushResult(
                    GitPushStatus.ReferenceMoved, current, $"{movedReason} The server says: {result.Reason}", result.ServerMessages);
        }
        catch (Exception e) when (e is GitException or HttpRequestException or IOException or OperationCanceledException)
        {
            // The refusal is certain. Only its explanation is missing.
            return result;
        }
    }

    public async ValueTask<(ObjectId? Id, GitHashAlgorithm Algorithm)> ReadReferenceAsync(GitPath name, CancellationToken cancellationToken)
    {
        await using var connection = await endpoint.Transport.ConnectAsync(GitService.ReceivePack, cancellationToken).ConfigureAwait(false);
        var server = await ReadAdvertisementAsync(connection, cancellationToken).ConfigureAwait(false);
        return (GetCurrentId(server, name), server.Algorithm);
    }

    private async ValueTask<ReferenceAdvertisement> ReadAdvertisementAsync(IGitConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            return await ReferenceAdvertisement.ReadAsync(new PacketReader(connection.Advertisement), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (endpoint.Credentials?.IsShownBy(e) == true)
        {
            throw endpoint.Credentials.Redact(e);
        }
    }

    /// <summary>
    /// Whether the server refused the request itself. Statuses from 500 are not a proof: a gateway can lose the answer
    /// of a server that did the work.
    /// </summary>
    private static bool IsRefusal(Exception error) =>
        error is GitHttpException { StatusCode: >= HttpStatusCode.Ambiguous and < HttpStatusCode.InternalServerError };

    private string Redact(string text) => endpoint.Credentials?.Redact(text) ?? text;

    private static ObjectId? GetCurrentId(ReferenceAdvertisement server, GitPath name) =>
        server.References.TryGetValue(name, out var id) ? id : null;

    private GitPushResult CreateResult(PushReport report, PushCommand command, ServerMessages messages)
    {
        var result = report.Commands[0];
        var lines = messages.GetLines().Select(Redact).ToList();
        if ((result.Error ?? report.UnpackError) is { } error)
        {
            // The first error is often only a consequence of the second.
            var reason = report.UnpackError is null || report.UnpackError == error ? error : $"{error} ({report.UnpackError})";
            return new GitPushResult(GitPushStatus.Rejected, null, Redact(reason), lines);
        }

        var others = result.Rewrites
            .Where(r => (r.Name ?? command.Name) != command.Name || (r.NewId ?? command.NewId) != command.NewId)
            .Select(r => $"'{UntrustedText.Neutralize((r.Name ?? command.Name).ToString())}' to {r.NewId ?? command.NewId}")
            .ToList();
        return others.Count == 0
            ? new GitPushResult(GitPushStatus.Updated, command.NewId.IsNull ? null : command.NewId, serverMessages: lines)
            : new GitPushResult(
                GitPushStatus.AcceptedDifferently, null, Redact($"The server changed {string.Join(", ", others)} instead."), lines);
    }
}
